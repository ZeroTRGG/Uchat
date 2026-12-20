using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using DotnetMls.Types;
using System.Text;

namespace AeroChat.Tests;

public sealed class MlsTests
{
    [Fact]
    public void TwoClients_CanExchangeMessages_AfterRestart()
    {
        var cipherSuite = new CipherSuite0x0001();

        var (alicePrivateKey, alicePublicKey) = cipherSuite.GenerateSignatureKeyPair();

        var (bobPrivateKey, bobPublicKey) = cipherSuite.GenerateSignatureKeyPair();

        var aliceGroup = MlsGroup.CreateGroup(cipherSuite, "Alice"u8.ToArray(), alicePrivateKey, alicePublicKey);

        var bobKeyPackage = MlsGroup.CreateKeyPackage(
            cipherSuite,
            "Bob"u8.ToArray(),
            bobPrivateKey,
            bobPublicKey,
            out var bobInitPrivateKey,
            out var bobHpkePrivateKey);

        var proposals = aliceGroup.ProposeAdd([bobKeyPackage]);

        var (_, welcome) = aliceGroup.Commit(proposals);

        Assert.NotNull(welcome);

        aliceGroup.MergePendingCommit();

        var bobGroup = MlsGroup.ProcessWelcome(
            cipherSuite,
            welcome,
            bobKeyPackage,
            bobInitPrivateKey,
            bobHpkePrivateKey,
            bobPrivateKey);

        Assert.Equal(aliceGroup.GroupId, bobGroup.GroupId);
        Assert.Equal(aliceGroup.Epoch, bobGroup.Epoch);

        SendAndVerify(aliceGroup, bobGroup, "Hello Bob!");
        SendAndVerify(bobGroup, aliceGroup, "Hello Alice!");

        var aliceState = aliceGroup.Export();
        var bobState = bobGroup.Export();

        var restoredAlice = MlsGroup.Import(aliceState, cipherSuite);
        var restoredBob = MlsGroup.Import(bobState, cipherSuite);

        SendAndVerify(restoredAlice, restoredBob, "After restart!");
        SendAndVerify(restoredBob, restoredAlice, "Still working!");
    }

    private static void SendAndVerify(
        MlsGroup sender,
        MlsGroup receiver,
        string message)
    {
        var plaintext = Encoding.UTF8.GetBytes(message);

        var encrypted = sender.EncryptApplicationMessage(plaintext);

        var serialized = TlsCodec.Serialize(encrypted.WriteTo);

        var received = PrivateMessage.ReadFrom(new TlsReader(serialized));

        var (decrypted, senderIndex) = receiver.DecryptApplicationMessage(received);

        Assert.Equal(plaintext, decrypted);
        Assert.Equal(sender.MyLeafIndex, senderIndex);
    }
}