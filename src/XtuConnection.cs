using System;
using System.ServiceModel;

namespace HardwareDeck
{
    // Share the transport configuration, never the live channel or retry state.
    internal sealed class XtuConnection<T> where T : class
    {
        readonly Func<T> open;
        ChannelFactory<T> factory;
        T channel;

        internal XtuConnection(Func<T> open, int timeoutMs, int maxBytes, int? maxArrayLength = null)
        {
            this.open = open ?? (() => Connect(TimeSpan.FromMilliseconds(timeoutMs), maxBytes, maxArrayLength));
        }

        T Connect(TimeSpan timeout, int maxBytes, int? maxArrayLength)
        {
            var binding = new NetNamedPipeBinding(NetNamedPipeSecurityMode.Transport)
            {
                OpenTimeout = timeout,
                SendTimeout = timeout,
                ReceiveTimeout = timeout,
                CloseTimeout = timeout,
                MaxReceivedMessageSize = maxBytes,
                MaxBufferSize = maxBytes
            };
            if (maxArrayLength.HasValue)
                binding.ReaderQuotas.MaxArrayLength = maxArrayLength.Value;
            factory = new ChannelFactory<T>(binding, new EndpointAddress("net.pipe://localhost/ExtremeTuningUtility/Tuning"));
            var client = factory.CreateChannel();
            ((IClientChannel)client).OperationTimeout = timeout;
            return client;
        }

        internal T Get()
        {
            if (channel == null)
                channel = open();
            return channel;
        }

        internal void Reset()
        {
            var connection = channel as ICommunicationObject;
            channel = null;
            if (connection != null)
                connection.Abort();
            if (factory != null)
                factory.Abort();
            factory = null;
        }
    }
}
