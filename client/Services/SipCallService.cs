using System;
using System.Net;
using System.Net.Sockets;
using SIPSorcery.Media;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;

namespace AeroChat.Services
{
    public class SipCallService
    {
        public event Action? IncomingCall;
        public event Action? CallEnded;
        public string IncomingCallerName { get; private set; } = "Incoming caller";

        SIPTransport sipTransport = new SIPTransport();
        SIPUserAgent userAgent;

        SIPServerUserAgent? incomingCall;

        int port;
        public int Port => port;

        bool isMuted;
        readonly object audioMuteLock = new();

        private static readonly object logLock = new();

        internal static void Log(string message)
        {
            Console.Error.WriteLine(message);
            if (!OperatingSystem.IsWindows())
                return;

            try
            {
                lock (logLock)
                {
                    var directory = Directory.CreateDirectory(Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AeroChat"));
                    File.AppendAllText(Path.Combine(directory.FullName, "calls.log"),
                        $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(ex.Message);
            }
        }


        IAudioSource? microphone;
        IAudioSink speakers;
        private IPAddress? incomingPeer;

        private static IPAddress? GetLocalAddress(IPAddress? peer)
        {
            if (peer == null)
                return null;
            if (peer.IsIPv4MappedToIPv6)
                peer = peer.MapToIPv4();

            // UDP Connect selects the interface for this peer without sending a packet.
            using var socket = new Socket(peer.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(peer, 5060);
            return ((IPEndPoint)socket.LocalEndPoint!).Address;
        }

        private static IPAddress? GetPeer(string destination)
        {
            var host = SIPURI.ParseSIPURIRelaxed(destination).HostAddress;
            return IPAddress.TryParse(host, out var address) ? address : null;
        }

        private VoIPMediaSession CreateAudioSession(IPAddress? localAddress)
        {
            Log($"Opening audio on {localAddress}");
            var encoder = new AudioEncoder(includeOpus: true);

            if (OperatingSystem.IsWindows())
                (microphone, speakers) = CallAudio.CreateWindows(encoder);
            else
                (microphone, speakers) = CallAudio.CreateSdl(encoder);

            microphone.OnAudioSourceError += error =>
                Log($"Microphone: {error}");
            speakers.OnAudioSinkError += error =>
                Log($"Speakers: {error}");

            microphone.RestrictFormats(f => f.Codec == AudioCodecsEnum.OPUS);
            speakers.RestrictFormats(f => f.Codec == AudioCodecsEnum.OPUS);

            var mediaSession = new VoIPMediaSession(new MediaEndPoints
            {
                AudioSource = microphone,
                AudioSink = speakers
            }, localAddress, 0, null);

            int received = 0;
            int captured = 0;
            mediaSession.OnRtpPacketReceived += (endpoint, type, packet) =>
            {
                if (type == SIPSorcery.Net.SDPMediaTypesEnum.audio &&
                    Interlocked.Exchange(ref received, 1) == 0)
                    Log($"First audio RTP received from {endpoint}");
            };
            mediaSession.OnStarted += () =>
                Log($"Audio RTP: local {localAddress}, remote {mediaSession.AudioDestinationEndPoint}");

            lock (audioMuteLock)
                isMuted = false;
                
            microphone.OnAudioSourceEncodedSample -= mediaSession.SendAudio;
            microphone.OnAudioSourceEncodedSample += (duration, sample) =>
            {
                if (Interlocked.Exchange(ref captured, 1) == 0)
                    Log($"First encoded microphone sample: {sample.Length} bytes");
                lock (audioMuteLock)
                {
                    if (!isMuted)
                        mediaSession.SendAudio(duration, sample);
                }
            };

            if (!OperatingSystem.IsWindows())
            {
                mediaSession.OnAudioFormatsNegotiated += formats =>
                {
                    if (formats.Count > 0)
                        speakers.SetAudioSinkFormat(formats[0]);
                };
            }

            return mediaSession;
        }




        public SipCallService(int port)
        {
            userAgent = new SIPUserAgent(sipTransport, null, true);
            userAgent.OnCallHungup += _ => NotifyCallEnded();
            userAgent.ServerCallCancelled += delegate { NotifyCallEnded(); };
            userAgent.ServerCallRingTimeout += _ => NotifyCallEnded();
            this.port = port;
        }

        public void Start()
        {
            var channel = new SIPUDPChannel(new IPEndPoint(IPAddress.Any, port));
            sipTransport.AddSIPChannel(channel);
            port = channel.Port;
            userAgent.OnIncomingCall += (ua, req) =>
            {
                Log($"Incoming SIP from {req.RemoteSIPEndPoint}");
                incomingCall = userAgent.AcceptCall(req);
                incomingPeer = req.RemoteSIPEndPoint.Address;
                IncomingCallerName = req.Header.From.FromName
                    ?? req.Header.From.FromURI.User
                    ?? "Incoming caller";
                IncomingCall?.Invoke();
            };

        }
        public void Stop()
        {
            sipTransport.Shutdown();
        }

        public void EndCall()
        {
            if (userAgent.IsCallActive)
                userAgent.Hangup();
            else if (incomingCall != null)
                incomingCall.Reject(SIPResponseStatusCodesEnum.Decline, null, null);
            else
                userAgent.Cancel();

            NotifyCallEnded();
        }

        private void NotifyCallEnded()
        {
            incomingCall = null;
            incomingPeer = null;
            CallEnded?.Invoke();
        }

        public Task<bool> Answer(IPAddress? publicIpAddress = null)
        {

            if (incomingCall == null)
            {
                return Task.FromResult(false);

            }
            var localAddress = GetLocalAddress(incomingPeer);
            var mediaSession = CreateAudioSession(localAddress);
            return userAgent.Answer(incomingCall, mediaSession, publicIpAddress ?? localAddress);
        }

        public Task<bool> Call(SIPCallDescriptor callDescriptor, int ringTimeout = 0)
        {
            var mediaSession = CreateAudioSession(GetLocalAddress(GetPeer(callDescriptor.Uri)));


            return userAgent.Call(callDescriptor, mediaSession, ringTimeout);
        }


        //overload
        public Task<bool> Call(string destination, int ringTimeout = 20)
        {
            var mediaSession = CreateAudioSession(GetLocalAddress(GetPeer(destination)));



            return userAgent.Call(destination, null, null, mediaSession, ringTimeout);
        }

        public Task PauseAudio()
        {
            if (microphone == null)
            {
                return  Task.CompletedTask;
            }
            lock (audioMuteLock)
                isMuted = true;
            return Task.CompletedTask;
        }

        public Task ResumeAudio()
        {
            if (microphone == null)
            {
                return  Task.CompletedTask;
            }
            lock (audioMuteLock)
                isMuted = false;
            return Task.CompletedTask;
        }

    }
}
