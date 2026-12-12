using System;
using System.ServiceModel;

namespace HardwareDeck
{
    // The installed AWCC IntelCpuInfo voltage getter calls this same local XTU operation.
    // Deliberately expose only the getter: the full SDK also initializes tuning/profile state.
    [ServiceContract(Name = "IXtuTuning", Namespace = "http://tempuri.org/")]
    public interface IXtuVoltageReadOnly
    {
        [OperationContract(Action = "http://tempuri.org/IXtuTuning/GetCoreVoltageValue", ReplyAction = "http://tempuri.org/IXtuTuning/GetCoreVoltageValueResponse")]
        decimal GetCoreVoltageValue();
    }

    public sealed class XtuVoltageReader : IDisposable
    {
        public const string Source = "Intel XTU · AWCC CPU voltage source";
        readonly XtuConnection<IXtuVoltageReadOnly> connection;
        readonly Func<DateTime> utcNow;
        readonly bool administrator;
        DateTime? lastFailure;
        bool disposed;
        public string Status { get; private set; }

        public XtuVoltageReader() : this(null, () => DateTime.UtcNow, Collector.IsAdmin) { }

        internal XtuVoltageReader(Func<IXtuVoltageReadOnly> open, Func<DateTime> utcNow, bool administrator)
        {
            connection = new XtuConnection<IXtuVoltageReadOnly>(open, 750, 65536);
            this.utcNow = utcNow;
            this.administrator = administrator;
            Status = "Waiting for the AWCC/Intel XTU voltage source";
        }

        public double? Read()
        {
            if (disposed)
                return null;
            if (!administrator)
            {
                Status = "AWCC/Intel XTU voltage requires administrator access";
                return null;
            }

            if (lastFailure.HasValue)
            {
                double elapsed = (utcNow() - lastFailure.Value).TotalSeconds;
                if (elapsed >= 0 && elapsed < 60)
                    return null;
            }
            try
            {
                var value = Values.Range((double)connection.Get().GetCoreVoltageValue(), 0.1, 2.5);
                if (value.HasValue)
                {
                    lastFailure = null;
                    Status = Source;
                    return value;
                }

                Status = "AWCC/Intel XTU returned no valid CPU voltage; retrying in 60 s";
            }
            catch (Exception ex)
            {
                Status = "AWCC/Intel XTU voltage unavailable (" + ex.GetType().Name + "); retrying in 60 s";
            }

            connection.Reset();
            lastFailure = utcNow();
            return null;
        }

        public void Dispose()
        {
            disposed = true;
            connection.Reset();
        }
    }
}
