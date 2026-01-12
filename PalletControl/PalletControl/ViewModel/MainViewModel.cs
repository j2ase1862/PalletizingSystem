using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using PalletControl.Hardware;
using PalletControl.Communication;
using PalletControl.Services;

namespace PalletControl.ViewModel
{
    public class MainViewModel : ViewModelBase, IDisposable
    {
        #region Fields

        private Pci7432Device _ioDevice;
        private ModbusClient _modbusClient;
        private ConveyorControlService _conveyorService;
        private Dispatcher _dispatcher;
        private bool _disposed;

        private bool _isInitialized;
        private bool _isMonitoring;
        private bool _isCobotConnected;
        private string _cobotIpAddress = "192.168.0.100";
        private int _cobotPort = 502;
        private string _statusMessage = "Ready";
        private string _currentState = "Idle";

        private bool _sensorAState;
        private bool _sensorBState;
        private bool _conveyorRunning;
        private bool _placeCompleteSignal;
        private bool _simulationMode = true;

        #endregion

        #region Properties

        public bool IsInitialized
        {
            get => _isInitialized;
            set => SetProperty(ref _isInitialized, value);
        }

        public bool IsMonitoring
        {
            get => _isMonitoring;
            set => SetProperty(ref _isMonitoring, value);
        }

        public bool IsCobotConnected
        {
            get => _isCobotConnected;
            set => SetProperty(ref _isCobotConnected, value);
        }

        public string CobotIpAddress
        {
            get => _cobotIpAddress;
            set => SetProperty(ref _cobotIpAddress, value);
        }

        public int CobotPort
        {
            get => _cobotPort;
            set => SetProperty(ref _cobotPort, value);
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        public string CurrentState
        {
            get => _currentState;
            set => SetProperty(ref _currentState, value);
        }

        public bool SensorAState
        {
            get => _sensorAState;
            set => SetProperty(ref _sensorAState, value);
        }

        public bool SensorBState
        {
            get => _sensorBState;
            set => SetProperty(ref _sensorBState, value);
        }

        public bool ConveyorRunning
        {
            get => _conveyorRunning;
            set => SetProperty(ref _conveyorRunning, value);
        }

        public bool PlaceCompleteSignal
        {
            get => _placeCompleteSignal;
            set => SetProperty(ref _placeCompleteSignal, value);
        }

        public bool SimulationMode
        {
            get => _simulationMode;
            set => SetProperty(ref _simulationMode, value);
        }

        public ObservableCollection<IoChannelViewModel> InputChannels { get; } = new ObservableCollection<IoChannelViewModel>();
        public ObservableCollection<IoChannelViewModel> OutputChannels { get; } = new ObservableCollection<IoChannelViewModel>();
        public ObservableCollection<string> LogMessages { get; } = new ObservableCollection<string>();

        #endregion

        #region Commands

        public ICommand InitializeCommand { get; }
        public ICommand StartMonitoringCommand { get; }
        public ICommand StopMonitoringCommand { get; }
        public ICommand ConnectCobotCommand { get; }
        public ICommand DisconnectCobotCommand { get; }
        public ICommand ToggleOutputCommand { get; }
        public ICommand ClearLogCommand { get; }

        public ICommand SimulateSensorAOnCommand { get; }
        public ICommand SimulateSensorAOffCommand { get; }
        public ICommand SimulateSensorBOnCommand { get; }
        public ICommand SimulateSensorBOffCommand { get; }
        public ICommand SimulatePlaceCompleteCommand { get; }

        #endregion

        #region Constructor

        public MainViewModel()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;

            InitializeCommand = new RelayCommand(async () => await InitializeAsync());
            StartMonitoringCommand = new RelayCommand(StartMonitoring, () => IsInitialized && !IsMonitoring);
            StopMonitoringCommand = new RelayCommand(StopMonitoring, () => IsMonitoring);
            ConnectCobotCommand = new RelayCommand(async () => await ConnectCobotAsync(), () => IsInitialized && !IsCobotConnected);
            DisconnectCobotCommand = new RelayCommand(DisconnectCobot, () => IsCobotConnected);
            ToggleOutputCommand = new RelayCommand(ToggleOutput);
            ClearLogCommand = new RelayCommand(ClearLog);

            SimulateSensorAOnCommand = new RelayCommand(() => SimulateSensor(0, true));
            SimulateSensorAOffCommand = new RelayCommand(() => SimulateSensor(0, false));
            SimulateSensorBOnCommand = new RelayCommand(() => SimulateSensor(1, true));
            SimulateSensorBOffCommand = new RelayCommand(() => SimulateSensor(1, false));
            SimulatePlaceCompleteCommand = new RelayCommand(SimulatePlaceComplete);

            InitializeChannels();
        }

        #endregion

        #region Initialization

        private void InitializeChannels()
        {
            for (int i = 0; i < 32; i++)
            {
                string inputName = i == 0 ? "Sensor A" : (i == 1 ? "Sensor B" : $"IN{i}");
                var inputChannel = new IoChannelViewModel(i, false, inputName);
                InputChannels.Add(inputChannel);

                string outputName = i == 0 ? "Conveyor" : $"OUT{i}";
                var outputChannel = new IoChannelViewModel(i, true, outputName);
                outputChannel.ToggleCommand = new RelayCommand(o => ToggleOutput(o));
                OutputChannels.Add(outputChannel);
            }
        }

        private Task InitializeAsync()
        {
            try
            {
                StatusMessage = "Initializing...";

                _ioDevice = new Pci7432Device(_simulationMode);
                _modbusClient = new ModbusClient(_simulationMode);

                _ioDevice.ErrorOccurred += (s, e) => AddLog($"IO Error: {e}");
                _modbusClient.ErrorOccurred += (s, e) => AddLog($"Modbus Error: {e}");
                _modbusClient.ConnectionChanged += (s, connected) =>
                {
                    _dispatcher.Invoke(() => IsCobotConnected = connected);
                };

                bool result = _ioDevice.Initialize();
                if (!result)
                {
                    StatusMessage = "Failed to initialize PCI-7432";
                    AddLog("Failed to initialize PCI-7432 board");
                    return Task.CompletedTask;
                }

                _conveyorService = new ConveyorControlService(_ioDevice, _modbusClient);
                _conveyorService.StateChanged += OnStateChanged;
                _conveyorService.SensorAChanged += OnSensorAChanged;
                _conveyorService.SensorBChanged += OnSensorBChanged;
                _conveyorService.ConveyorRunningChanged += OnConveyorRunningChanged;
                _conveyorService.PlaceCompleteChanged += OnPlaceCompleteChanged;
                _conveyorService.LogMessage += OnLogMessage;
                _conveyorService.ErrorOccurred += OnErrorOccurred;
                _conveyorService.InputsUpdated += OnInputsUpdated;

                IsInitialized = true;
                StatusMessage = _simulationMode ? "Initialized (Simulation Mode)" : "Initialized";
                AddLog(_simulationMode ? "System initialized in simulation mode" : "System initialized");
            }
            catch (Exception ex)
            {
                StatusMessage = $"Initialization error: {ex.Message}";
                AddLog($"Initialization error: {ex.Message}");
            }

            return Task.CompletedTask;
        }

        #endregion

        #region Monitoring

        private void StartMonitoring()
        {
            if (_conveyorService == null)
                return;

            _conveyorService.StartMonitoring();
            IsMonitoring = true;
            StatusMessage = "Monitoring...";
            AddLog("Monitoring started");
        }

        private void StopMonitoring()
        {
            if (_conveyorService == null)
                return;

            _conveyorService.StopMonitoring();
            IsMonitoring = false;
            StatusMessage = "Monitoring stopped";
            AddLog("Monitoring stopped");
        }

        #endregion

        #region Cobot Connection

        private async Task ConnectCobotAsync()
        {
            try
            {
                StatusMessage = $"Connecting to Cobot at {CobotIpAddress}:{CobotPort}...";
                AddLog($"Connecting to Cobot at {CobotIpAddress}:{CobotPort}");

                bool result = await _modbusClient.ConnectAsync(CobotIpAddress, CobotPort);
                if (result)
                {
                    StatusMessage = "Cobot connected";
                    AddLog("Cobot connected successfully");
                }
                else
                {
                    StatusMessage = "Failed to connect to Cobot";
                    AddLog("Failed to connect to Cobot");
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Connection error: {ex.Message}";
                AddLog($"Connection error: {ex.Message}");
            }
        }

        private void DisconnectCobot()
        {
            _modbusClient?.Disconnect();
            StatusMessage = "Cobot disconnected";
            AddLog("Cobot disconnected");
        }

        #endregion

        #region Output Control

        private void ToggleOutput(object parameter)
        {
            if (parameter is IoChannelViewModel channel && _conveyorService != null)
            {
                bool newState = !channel.State;
                _conveyorService.SetOutput(channel.ChannelNumber, newState);
                channel.State = newState;
                AddLog($"Output {channel.ChannelNumber} ({channel.Name}): {(newState ? "ON" : "OFF")}");
            }
            else if (parameter is int channelNum && _conveyorService != null)
            {
                var channel2 = OutputChannels[channelNum];
                bool newState = !channel2.State;
                _conveyorService.SetOutput(channelNum, newState);
                channel2.State = newState;
                AddLog($"Output {channelNum}: {(newState ? "ON" : "OFF")}");
            }
        }

        #endregion

        #region Simulation

        private void SimulateSensor(int channel, bool state)
        {
            if (_ioDevice != null && _simulationMode)
            {
                _ioDevice.SetSimulatedInput(channel, state);
                AddLog($"Simulated Input {channel}: {(state ? "ON" : "OFF")}");
            }
        }

        private void SimulatePlaceComplete()
        {
            if (_modbusClient != null && _simulationMode)
            {
                _modbusClient.SetSimulatedHoldingRegister(ConveyorControlService.COBOT_PLACE_COMPLETE_ADDRESS, 1);
                AddLog("Simulated Place Complete signal: ON");
            }
        }

        #endregion

        #region Event Handlers

        private void OnStateChanged(object sender, ConveyorState state)
        {
            _dispatcher.Invoke(() =>
            {
                CurrentState = state.ToString();
            });
        }

        private void OnSensorAChanged(object sender, bool state)
        {
            _dispatcher.Invoke(() =>
            {
                SensorAState = state;
                if (InputChannels.Count > 0)
                    InputChannels[0].State = state;
            });
        }

        private void OnSensorBChanged(object sender, bool state)
        {
            _dispatcher.Invoke(() =>
            {
                SensorBState = state;
                if (InputChannels.Count > 1)
                    InputChannels[1].State = state;
            });
        }

        private void OnConveyorRunningChanged(object sender, bool state)
        {
            _dispatcher.Invoke(() =>
            {
                ConveyorRunning = state;
                if (OutputChannels.Count > 0)
                    OutputChannels[0].State = state;
            });
        }

        private void OnPlaceCompleteChanged(object sender, bool state)
        {
            _dispatcher.Invoke(() =>
            {
                PlaceCompleteSignal = state;
            });
        }

        private void OnInputsUpdated(object sender, EventArgs e)
        {
            _dispatcher.Invoke(() =>
            {
                if (_conveyorService != null)
                {
                    uint inputs = _conveyorService.GetAllInputs();
                    uint outputs = _conveyorService.GetAllOutputs();

                    for (int i = 0; i < 32; i++)
                    {
                        if (i < InputChannels.Count)
                            InputChannels[i].State = (inputs & (1u << i)) != 0;
                        if (i < OutputChannels.Count)
                            OutputChannels[i].State = (outputs & (1u << i)) != 0;
                    }
                }
            });
        }

        private void OnLogMessage(object sender, string message)
        {
            AddLog(message);
        }

        private void OnErrorOccurred(object sender, string message)
        {
            AddLog(message);
        }

        #endregion

        #region Logging

        private void AddLog(string message)
        {
            _dispatcher.Invoke(() =>
            {
                LogMessages.Insert(0, $"[{DateTime.Now:HH:mm:ss.fff}] {message}");
                while (LogMessages.Count > 1000)
                    LogMessages.RemoveAt(LogMessages.Count - 1);
            });
        }

        private void ClearLog()
        {
            LogMessages.Clear();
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
                _conveyorService?.Dispose();
                _modbusClient?.Dispose();
                _ioDevice?.Dispose();
            }

            _disposed = true;
        }

        ~MainViewModel()
        {
            Dispose(false);
        }

        #endregion
    }
}
