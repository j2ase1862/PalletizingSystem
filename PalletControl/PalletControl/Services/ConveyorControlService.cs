using System;
using System.Threading;
using System.Threading.Tasks;
using PalletControl.Hardware;
using PalletControl.Communication;

namespace PalletControl.Services
{
    public enum ConveyorState
    {
        Idle,
        WaitingForPallet,
        PalletOnSensorA,
        ConveyorRunning,
        PalletOnSensorB,
        Error
    }

    public class ConveyorControlService : IDisposable
    {
        #region Constants

        public const int SENSOR_A_CHANNEL = 0;
        public const int SENSOR_B_CHANNEL = 1;
        public const int CONVEYOR_OUTPUT_CHANNEL = 0;

        public const ushort COBOT_PICKUP_REQUEST_ADDRESS = 0;
        public const ushort COBOT_PLACE_COMPLETE_ADDRESS = 1;

        #endregion

        #region Fields

        private readonly Pci7432Device _ioDevice;
        private readonly ModbusClient _modbusClient;
        private CancellationTokenSource _cts;
        private Task _monitoringTask;
        private bool _disposed;
        private readonly object _lock = new object();

        private ConveyorState _currentState;
        private bool _sensorAState;
        private bool _sensorBState;
        private bool _conveyorRunning;
        private bool _placeCompleteSignal;
        private int _monitoringIntervalMs = 50;

        #endregion

        #region Properties

        public ConveyorState CurrentState => _currentState;
        public bool SensorA => _sensorAState;
        public bool SensorB => _sensorBState;
        public bool ConveyorRunning => _conveyorRunning;
        public bool PlaceCompleteSignal => _placeCompleteSignal;
        public bool IsMonitoring => _monitoringTask != null && !_monitoringTask.IsCompleted;
        public int MonitoringIntervalMs
        {
            get => _monitoringIntervalMs;
            set => _monitoringIntervalMs = Math.Max(10, value);
        }

        #endregion

        #region Events

        public event EventHandler<ConveyorState> StateChanged;
        public event EventHandler<bool> SensorAChanged;
        public event EventHandler<bool> SensorBChanged;
        public event EventHandler<bool> ConveyorRunningChanged;
        public event EventHandler<bool> PlaceCompleteChanged;
        public event EventHandler<string> LogMessage;
        public event EventHandler<string> ErrorOccurred;
        public event EventHandler InputsUpdated;

        #endregion

        #region Constructor

        public ConveyorControlService(Pci7432Device ioDevice, ModbusClient modbusClient)
        {
            _ioDevice = ioDevice ?? throw new ArgumentNullException(nameof(ioDevice));
            _modbusClient = modbusClient ?? throw new ArgumentNullException(nameof(modbusClient));
            _currentState = ConveyorState.Idle;
        }

        #endregion

        #region Monitoring

        public void StartMonitoring()
        {
            lock (_lock)
            {
                if (_monitoringTask != null && !_monitoringTask.IsCompleted)
                    return;

                _cts = new CancellationTokenSource();
                _monitoringTask = Task.Run(() => MonitoringLoop(_cts.Token));
                OnLogMessage("Monitoring started");
            }
        }

        public void StopMonitoring()
        {
            lock (_lock)
            {
                if (_cts != null)
                {
                    _cts.Cancel();
                    try
                    {
                        _monitoringTask?.Wait(1000);
                    }
                    catch (AggregateException) { }
                    _cts.Dispose();
                    _cts = null;
                }
                OnLogMessage("Monitoring stopped");
            }
        }

        private async Task MonitoringLoop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await ReadSensorsAsync();
                    await ProcessControlLogicAsync();
                    InputsUpdated?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception ex)
                {
                    OnErrorOccurred($"Monitoring error: {ex.Message}");
                }

                try
                {
                    await Task.Delay(_monitoringIntervalMs, token);
                }
                catch (TaskCanceledException)
                {
                    break;
                }
            }
        }

        private async Task ReadSensorsAsync()
        {
            bool newSensorA = _ioDevice.ReadInput(SENSOR_A_CHANNEL);
            bool newSensorB = _ioDevice.ReadInput(SENSOR_B_CHANNEL);

            if (newSensorA != _sensorAState)
            {
                _sensorAState = newSensorA;
                SensorAChanged?.Invoke(this, _sensorAState);
                OnLogMessage($"Sensor A: {(_sensorAState ? "ON" : "OFF")}");
            }

            if (newSensorB != _sensorBState)
            {
                _sensorBState = newSensorB;
                SensorBChanged?.Invoke(this, _sensorBState);
                OnLogMessage($"Sensor B: {(_sensorBState ? "ON" : "OFF")}");
            }

            if (_modbusClient.IsConnected)
            {
                try
                {
                    var registers = await _modbusClient.ReadHoldingRegistersAsync(COBOT_PLACE_COMPLETE_ADDRESS, 1);
                    bool newPlaceComplete = registers[0] != 0;

                    if (newPlaceComplete != _placeCompleteSignal)
                    {
                        _placeCompleteSignal = newPlaceComplete;
                        PlaceCompleteChanged?.Invoke(this, _placeCompleteSignal);
                        OnLogMessage($"Place complete signal: {(_placeCompleteSignal ? "ON" : "OFF")}");
                    }
                }
                catch (Exception ex)
                {
                    OnErrorOccurred($"Modbus read error: {ex.Message}");
                }
            }
        }

        private async Task ProcessControlLogicAsync()
        {
            ConveyorState newState = _currentState;

            // Sensor A OFF (0) - No pallet detected at start position
            // Need to request pickup from Cobot
            if (!_sensorAState)
            {
                await SendPickupRequestAsync();
                newState = ConveyorState.WaitingForPallet;
            }

            // Sensor B OFF (0) AND Sensor A ON (1) AND Place complete signal ON (1)
            // Start conveyor
            if (!_sensorBState && _sensorAState && _placeCompleteSignal)
            {
                SetConveyor(true);
                newState = ConveyorState.ConveyorRunning;
            }

            // Sensor B ON (1) - Pallet reached end position
            // Stop conveyor
            if (_sensorBState)
            {
                SetConveyor(false);
                newState = ConveyorState.PalletOnSensorB;

                // Reset place complete signal
                if (_placeCompleteSignal)
                {
                    await ResetPlaceCompleteAsync();
                }
            }

            if (newState != _currentState)
            {
                _currentState = newState;
                StateChanged?.Invoke(this, _currentState);
                OnLogMessage($"State changed: {_currentState}");
            }
        }

        #endregion

        #region Control Methods

        private async Task SendPickupRequestAsync()
        {
            if (!_modbusClient.IsConnected)
                return;

            try
            {
                await _modbusClient.WriteSingleRegisterAsync(COBOT_PICKUP_REQUEST_ADDRESS, 1);
                OnLogMessage("Pickup request sent to Cobot");
            }
            catch (Exception ex)
            {
                OnErrorOccurred($"Failed to send pickup request: {ex.Message}");
            }
        }

        private async Task ResetPlaceCompleteAsync()
        {
            if (!_modbusClient.IsConnected)
                return;

            try
            {
                await _modbusClient.WriteSingleRegisterAsync(COBOT_PLACE_COMPLETE_ADDRESS, 0);
                _placeCompleteSignal = false;
                PlaceCompleteChanged?.Invoke(this, false);
                OnLogMessage("Place complete signal reset");
            }
            catch (Exception ex)
            {
                OnErrorOccurred($"Failed to reset place complete: {ex.Message}");
            }
        }

        public void SetConveyor(bool on)
        {
            bool success = _ioDevice.WriteOutput(CONVEYOR_OUTPUT_CHANNEL, on);
            if (success)
            {
                if (on != _conveyorRunning)
                {
                    _conveyorRunning = on;
                    ConveyorRunningChanged?.Invoke(this, _conveyorRunning);
                    OnLogMessage($"Conveyor: {(_conveyorRunning ? "ON" : "OFF")}");
                }
            }
            else
            {
                OnErrorOccurred($"Failed to set conveyor {(on ? "ON" : "OFF")}");
            }
        }

        public void SetOutput(int channel, bool state)
        {
            bool success = _ioDevice.WriteOutput(channel, state);
            if (!success)
            {
                OnErrorOccurred($"Failed to set output channel {channel}");
            }
        }

        public bool GetInput(int channel)
        {
            return _ioDevice.ReadInput(channel);
        }

        public bool GetOutput(int channel)
        {
            return _ioDevice.ReadOutput(channel);
        }

        public uint GetAllInputs()
        {
            return _ioDevice.ReadAllInputs();
        }

        public uint GetAllOutputs()
        {
            return _ioDevice.ReadAllOutputs();
        }

        #endregion

        #region Private Methods

        private void OnLogMessage(string message)
        {
            LogMessage?.Invoke(this, $"[{DateTime.Now:HH:mm:ss.fff}] {message}");
        }

        private void OnErrorOccurred(string message)
        {
            ErrorOccurred?.Invoke(this, $"[{DateTime.Now:HH:mm:ss.fff}] ERROR: {message}");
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
                StopMonitoring();
            }

            _disposed = true;
        }

        ~ConveyorControlService()
        {
            Dispose(false);
        }

        #endregion
    }
}
