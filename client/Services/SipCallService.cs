using System;
using System.Net;
using SIPSorcery.Media;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;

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
            var mediaSession = new VoIPMediaSession();



            return userAgent.Answer(incomingCall, mediaSession, publicIpAddress);
        }   
        
        public Task<bool> Call(SIPCallDescriptor callDescriptor, int ringTimeout = 0)
        {
            var mediaSession = new VoIPMediaSession();
            return userAgent.Call(callDescriptor, mediaSession,ringTimeout);
        }



        public Task<bool> Call(string destination, int ringTimeout = 20) //for test
        {
            var mediaSession = new VoIPMediaSession();

            return userAgent.Call(destination, null, null, mediaSession, ringTimeout);
        }
    }
}
