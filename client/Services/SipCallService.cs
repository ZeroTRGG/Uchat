using System;
using System.Net;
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

        //audio

        IAudioSource? microphone;
        IAudioSink speakers;
        private VoIPMediaSession CreateAudioSession()
        {
            var encoder = new AudioEncoder(includeOpus: true);

            if (OperatingSystem.IsWindows())
                (microphone, speakers) = CallAudio.CreateWindows(encoder);
            else
                (microphone, speakers) = CallAudio.CreateSdl(encoder);

            microphone.OnAudioSourceError += error =>
                Console.Error.WriteLine($"Microphone: {error}");
            speakers.OnAudioSinkError += error =>
                Console.Error.WriteLine($"Speakers: {error}");

            microphone.RestrictFormats(f => f.Codec == AudioCodecsEnum.OPUS);
            speakers.RestrictFormats(f => f.Codec == AudioCodecsEnum.OPUS);

            var mediaSession = new VoIPMediaSession(new MediaEndPoints
            {
                AudioSource = microphone,
                AudioSink = speakers
            });

            lock (audioMuteLock)
                isMuted = false;
                
            microphone.OnAudioSourceEncodedSample -= mediaSession.SendAudio;
            microphone.OnAudioSourceEncodedSample += (duration, sample) =>
            {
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
                incomingCall = userAgent.AcceptCall(req);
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
            CallEnded?.Invoke();
        }

        public Task<bool> Answer(IPAddress publicIpAddress = null)
        {

            if (incomingCall == null)
            {
                return Task.FromResult(false);

            }
            var mediaSession = CreateAudioSession();




            return userAgent.Answer(incomingCall, mediaSession, publicIpAddress);
        }

        public Task<bool> Call(SIPCallDescriptor callDescriptor, int ringTimeout = 0)
        {
            var mediaSession = CreateAudioSession();


            return userAgent.Call(callDescriptor, mediaSession, ringTimeout);
        }


        //overload
        public Task<bool> Call(string destination, int ringTimeout = 20)
        {
            var mediaSession = CreateAudioSession();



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
