using DotnetMls.Codec;
using DotnetMls.Crypto;
using DotnetMls.Group;
using DotnetMls.Types;
using System.Text;

namespace AeroChat.Tests;

public sealed class MlsTests
{
    [Fact]
    public void ThreeClients_CanSynchronizeMissedEpochs_AfterRestart()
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


        var offlineBobState = restoredBob.Export();
        var previousEpoch = restoredAlice.Epoch;

        var (stevePrivateKey, stevePublicKey) = cipherSuite.GenerateSignatureKeyPair();

        var stevePackage = MlsGroup.CreateKeyPackage(cipherSuite, "Steve"u8.ToArray(), stevePrivateKey, stevePublicKey, out var steveInitKey, out var steveHpkeKey);

        var (addCommit, steveWelcome) = restoredAlice.Commit(restoredAlice.ProposeAdd([stevePackage]));

        Assert.NotNull(steveWelcome);

        restoredAlice.MergePendingCommit();

        var steve = MlsGroup.ProcessWelcome(cipherSuite, steveWelcome, stevePackage, steveInitKey, steveHpkeKey, stevePrivateKey);

        Assert.Equal(restoredAlice.Epoch, steve.Epoch);

        SendAndVerify(restoredAlice, steve, "Welcome Steve!");
        SendAndVerify(steve, restoredAlice, "Hello everyone!");

        var (removeCommit, _) = restoredAlice.Commit([restoredAlice.ProposeRemove(steve.MyLeafIndex)]);

        restoredAlice.MergePendingCommit();

        Assert.Equal(previousEpoch + 2, restoredAlice.Epoch);


        var onlineBob = MlsGroup.Import(offlineBobState, cipherSuite);

        Assert.Equal(previousEpoch, onlineBob.Epoch);


        foreach (var commit in new[] { addCommit, removeCommit })
        {
            var serialized = TlsCodec.Serialize(commit.WriteTo);

            var received = PrivateMessage.ReadFrom(new TlsReader(serialized));

            onlineBob.ProcessCommit(received);
        }

        Assert.Equal(restoredAlice.Epoch, onlineBob.Epoch);
        Assert.Equal(restoredAlice.GroupId, onlineBob.GroupId);

        SendAndVerify(restoredAlice, onlineBob, "Steve has left.");
        SendAndVerify(onlineBob, restoredAlice, "I'm back online!");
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