using System;
using System.Runtime.InteropServices;

namespace PalletControl.Hardware
{
    public class Pci7432Device : IDisposable
    {
        #region PCI-7432 DLL Import (DASK Library)

        [DllImport("PCI-Dask.dll")]
        private static extern short Register_Card(ushort cardType, ushort cardNum);

        [DllImport("PCI-Dask.dll")]
        private static extern short Release_Card(ushort cardNum);

        [DllImport("PCI-Dask.dll")]
        private static extern short DI_ReadPort(ushort cardNum, ushort port, out uint value);

        [DllImport("PCI-Dask.dll")]
        private static extern short DO_WritePort(ushort cardNum, ushort port, uint value);

        [DllImport("PCI-Dask.dll")]
        private static extern short DI_ReadLine(ushort cardNum, ushort port, ushort line, out ushort state);

        [DllImport("PCI-Dask.dll")]
        private static extern short DO_WriteLine(ushort cardNum, ushort port, ushort line, ushort state);

        #endregion

        #region Constants

        private const ushort PCI_7432 = 0x11;
        private const ushort DI_PORT = 0;
        private const ushort DO_PORT = 1;

        public const int INPUT_CHANNEL_COUNT = 32;
        public const int OUTPUT_CHANNEL_COUNT = 32;

        #endregion

        #region Fields

        private ushort _cardNum;
        private bool _isInitialized;
        private bool _disposed;
        private readonly object _lock = new object();

        private bool _simulationMode;
        private uint _simulatedInputValue;
        private uint _simulatedOutputValue;

        #endregion

        #region Properties

        public bool IsInitialized => _isInitialized;
        public bool SimulationMode => _simulationMode;

        #endregion

        #region Events

        public event EventHandler<string> ErrorOccurred;

        #endregion

        #region Constructor

        public Pci7432Device(bool simulationMode = false)
        {
            _simulationMode = simulationMode;
        }

        #endregion

        #region Public Methods

        public bool Initialize(ushort cardNum = 0)
        {
            lock (_lock)
            {
                if (_isInitialized)
                    return true;

                _cardNum = cardNum;

                if (_simulationMode)
                {
                    _isInitialized = true;
                    return true;
                }

                try
                {
                    short result = Register_Card(PCI_7432, cardNum);
                    if (result < 0)
                    {
                        OnErrorOccurred($"Failed to register PCI-7432 card. Error code: {result}");
                        return false;
                    }

                    _isInitialized = true;
                    return true;
                }
                catch (DllNotFoundException ex)
                {
                    OnErrorOccurred($"PCI-Dask.dll not found. Switching to simulation mode. {ex.Message}");
                    _simulationMode = true;
                    _isInitialized = true;
                    return true;
                }
                catch (Exception ex)
                {
                    OnErrorOccurred($"Error initializing PCI-7432: {ex.Message}");
                    return false;
                }
            }
        }

        public uint ReadAllInputs()
        {
            lock (_lock)
            {
                if (!_isInitialized)
                    return 0;

                if (_simulationMode)
                    return _simulatedInputValue;

                try
                {
                    short result = DI_ReadPort(_cardNum, DI_PORT, out uint value);
                    if (result < 0)
                    {
                        OnErrorOccurred($"Failed to read input port. Error code: {result}");
                        return 0;
                    }
                    return value;
                }
                catch (Exception ex)
                {
                    OnErrorOccurred($"Error reading inputs: {ex.Message}");
                    return 0;
                }
            }
        }

        public bool ReadInput(int channel)
        {
            if (channel < 0 || channel >= INPUT_CHANNEL_COUNT)
                throw new ArgumentOutOfRangeException(nameof(channel));

            uint allInputs = ReadAllInputs();
            return (allInputs & (1u << channel)) != 0;
        }

        public uint ReadAllOutputs()
        {
            lock (_lock)
            {
                if (_simulationMode)
                    return _simulatedOutputValue;

                return _simulatedOutputValue;
            }
        }

        public bool ReadOutput(int channel)
        {
            if (channel < 0 || channel >= OUTPUT_CHANNEL_COUNT)
                throw new ArgumentOutOfRangeException(nameof(channel));

            uint allOutputs = ReadAllOutputs();
            return (allOutputs & (1u << channel)) != 0;
        }

        public bool WriteAllOutputs(uint value)
        {
            lock (_lock)
            {
                if (!_isInitialized)
                    return false;

                if (_simulationMode)
                {
                    _simulatedOutputValue = value;
                    return true;
                }

                try
                {
                    short result = DO_WritePort(_cardNum, DO_PORT, value);
                    if (result < 0)
                    {
                        OnErrorOccurred($"Failed to write output port. Error code: {result}");
                        return false;
                    }
                    _simulatedOutputValue = value;
                    return true;
                }
                catch (Exception ex)
                {
                    OnErrorOccurred($"Error writing outputs: {ex.Message}");
                    return false;
                }
            }
        }

        public bool WriteOutput(int channel, bool state)
        {
            if (channel < 0 || channel >= OUTPUT_CHANNEL_COUNT)
                throw new ArgumentOutOfRangeException(nameof(channel));

            lock (_lock)
            {
                if (!_isInitialized)
                    return false;

                if (_simulationMode)
                {
                    if (state)
                        _simulatedOutputValue |= (1u << channel);
                    else
                        _simulatedOutputValue &= ~(1u << channel);
                    return true;
                }

                try
                {
                    short result = DO_WriteLine(_cardNum, DO_PORT, (ushort)channel, (ushort)(state ? 1 : 0));
                    if (result < 0)
                    {
                        OnErrorOccurred($"Failed to write output line {channel}. Error code: {result}");
                        return false;
                    }

                    if (state)
                        _simulatedOutputValue |= (1u << channel);
                    else
                        _simulatedOutputValue &= ~(1u << channel);

                    return true;
                }
                catch (Exception ex)
                {
                    OnErrorOccurred($"Error writing output {channel}: {ex.Message}");
                    return false;
                }
            }
        }

        public void SetSimulatedInput(int channel, bool state)
        {
            if (!_simulationMode)
                return;

            lock (_lock)
            {
                if (state)
                    _simulatedInputValue |= (1u << channel);
                else
                    _simulatedInputValue &= ~(1u << channel);
            }
        }

        public void SetSimulatedInputValue(uint value)
        {
            if (!_simulationMode)
                return;

            lock (_lock)
            {
                _simulatedInputValue = value;
            }
        }

        #endregion

        #region Private Methods

        private void OnErrorOccurred(string message)
        {
            ErrorOccurred?.Invoke(this, message);
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
                return;

            if (disposing)
            {
                lock (_lock)
                {
                    if (_isInitialized && !_simulationMode)
                    {
                        try
                        {
                            Release_Card(_cardNum);
                        }
                        catch { }
                    }
                    _isInitialized = false;
                }
            }

            _disposed = true;
        }

        ~Pci7432Device()
        {
            Dispose(false);
        }

        #endregion
    }
}
