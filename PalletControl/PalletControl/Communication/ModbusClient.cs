using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace PalletControl.Communication
{
    public class ModbusClient : IDisposable
    {
        #region Fields

        private TcpClient _tcpClient;
        private NetworkStream _stream;
        private string _ipAddress;
        private int _port;
        private bool _isConnected;
        private bool _disposed;
        private readonly object _lock = new object();
        private ushort _transactionId;

        private bool _simulationMode;
        private ushort[] _simulatedHoldingRegisters;
        private ushort[] _simulatedInputRegisters;
        private bool[] _simulatedCoils;

        #endregion

        #region Constants

        private const int DEFAULT_TIMEOUT = 3000;
        private const int MODBUS_TCP_HEADER_SIZE = 7;
        private const int UNIT_ID = 1;

        public const byte FUNC_READ_COILS = 0x01;
        public const byte FUNC_READ_DISCRETE_INPUTS = 0x02;
        public const byte FUNC_READ_HOLDING_REGISTERS = 0x03;
        public const byte FUNC_READ_INPUT_REGISTERS = 0x04;
        public const byte FUNC_WRITE_SINGLE_COIL = 0x05;
        public const byte FUNC_WRITE_SINGLE_REGISTER = 0x06;
        public const byte FUNC_WRITE_MULTIPLE_COILS = 0x0F;
        public const byte FUNC_WRITE_MULTIPLE_REGISTERS = 0x10;

        #endregion

        #region Properties

        public bool IsConnected => _isConnected;
        public bool SimulationMode => _simulationMode;
        public string IpAddress => _ipAddress;
        public int Port => _port;

        #endregion

        #region Events

        public event EventHandler<string> ErrorOccurred;
        public event EventHandler<bool> ConnectionChanged;

        #endregion

        #region Constructor

        public ModbusClient(bool simulationMode = false)
        {
            _simulationMode = simulationMode;
            if (_simulationMode)
            {
                _simulatedHoldingRegisters = new ushort[100];
                _simulatedInputRegisters = new ushort[100];
                _simulatedCoils = new bool[100];
            }
        }

        #endregion

        #region Connection

        public async Task<bool> ConnectAsync(string ipAddress, int port, int timeout = DEFAULT_TIMEOUT)
        {
            _ipAddress = ipAddress;
            _port = port;

            if (_simulationMode)
            {
                _isConnected = true;
                ConnectionChanged?.Invoke(this, true);
                return true;
            }

            try
            {
                _tcpClient = new TcpClient();

                var connectTask = _tcpClient.ConnectAsync(ipAddress, port);
                if (await Task.WhenAny(connectTask, Task.Delay(timeout)) == connectTask)
                {
                    _stream = _tcpClient.GetStream();
                    _stream.ReadTimeout = timeout;
                    _stream.WriteTimeout = timeout;
                    _isConnected = true;
                    ConnectionChanged?.Invoke(this, true);
                    return true;
                }
                else
                {
                    OnErrorOccurred($"Connection timeout to {ipAddress}:{port}");
                    Disconnect();
                    return false;
                }
            }
            catch (Exception ex)
            {
                OnErrorOccurred($"Connection error: {ex.Message}");
                Disconnect();
                return false;
            }
        }

        public void Disconnect()
        {
            lock (_lock)
            {
                try
                {
                    _stream?.Close();
                    _tcpClient?.Close();
                }
                catch { }
                finally
                {
                    _stream = null;
                    _tcpClient = null;
                    _isConnected = false;
                    ConnectionChanged?.Invoke(this, false);
                }
            }
        }

        #endregion

        #region Read Operations

        public async Task<ushort[]> ReadHoldingRegistersAsync(ushort startAddress, ushort quantity)
        {
            if (_simulationMode)
            {
                await Task.Delay(10);
                var result = new ushort[quantity];
                for (int i = 0; i < quantity && (startAddress + i) < _simulatedHoldingRegisters.Length; i++)
                {
                    result[i] = _simulatedHoldingRegisters[startAddress + i];
                }
                return result;
            }

            return await ReadRegistersAsync(FUNC_READ_HOLDING_REGISTERS, startAddress, quantity);
        }

        public async Task<ushort[]> ReadInputRegistersAsync(ushort startAddress, ushort quantity)
        {
            if (_simulationMode)
            {
                await Task.Delay(10);
                var result = new ushort[quantity];
                for (int i = 0; i < quantity && (startAddress + i) < _simulatedInputRegisters.Length; i++)
                {
                    result[i] = _simulatedInputRegisters[startAddress + i];
                }
                return result;
            }

            return await ReadRegistersAsync(FUNC_READ_INPUT_REGISTERS, startAddress, quantity);
        }

        private async Task<ushort[]> ReadRegistersAsync(byte functionCode, ushort startAddress, ushort quantity)
        {
            if (!_isConnected)
                throw new InvalidOperationException("Not connected to Modbus server");

            byte[] request = BuildReadRequest(functionCode, startAddress, quantity);
            byte[] response = await SendRequestAsync(request);

            if (response == null || response.Length < 9)
                throw new Exception("Invalid response");

            int byteCount = response[8];
            ushort[] registers = new ushort[quantity];

            for (int i = 0; i < quantity; i++)
            {
                registers[i] = (ushort)((response[9 + i * 2] << 8) | response[10 + i * 2]);
            }

            return registers;
        }

        public async Task<bool[]> ReadCoilsAsync(ushort startAddress, ushort quantity)
        {
            if (_simulationMode)
            {
                await Task.Delay(10);
                var result = new bool[quantity];
                for (int i = 0; i < quantity && (startAddress + i) < _simulatedCoils.Length; i++)
                {
                    result[i] = _simulatedCoils[startAddress + i];
                }
                return result;
            }

            if (!_isConnected)
                throw new InvalidOperationException("Not connected to Modbus server");

            byte[] request = BuildReadRequest(FUNC_READ_COILS, startAddress, quantity);
            byte[] response = await SendRequestAsync(request);

            if (response == null || response.Length < 9)
                throw new Exception("Invalid response");

            int byteCount = response[8];
            bool[] coils = new bool[quantity];

            for (int i = 0; i < quantity; i++)
            {
                int byteIndex = i / 8;
                int bitIndex = i % 8;
                coils[i] = (response[9 + byteIndex] & (1 << bitIndex)) != 0;
            }

            return coils;
        }

        #endregion

        #region Write Operations

        public async Task<bool> WriteSingleRegisterAsync(ushort address, ushort value)
        {
            if (_simulationMode)
            {
                await Task.Delay(10);
                if (address < _simulatedHoldingRegisters.Length)
                {
                    _simulatedHoldingRegisters[address] = value;
                }
                return true;
            }

            if (!_isConnected)
                throw new InvalidOperationException("Not connected to Modbus server");

            byte[] request = BuildWriteSingleRegisterRequest(address, value);
            byte[] response = await SendRequestAsync(request);

            return response != null && response.Length >= 12;
        }

        public async Task<bool> WriteSingleCoilAsync(ushort address, bool value)
        {
            if (_simulationMode)
            {
                await Task.Delay(10);
                if (address < _simulatedCoils.Length)
                {
                    _simulatedCoils[address] = value;
                }
                return true;
            }

            if (!_isConnected)
                throw new InvalidOperationException("Not connected to Modbus server");

            byte[] request = BuildWriteSingleCoilRequest(address, value);
            byte[] response = await SendRequestAsync(request);

            return response != null && response.Length >= 12;
        }

        public async Task<bool> WriteMultipleRegistersAsync(ushort startAddress, ushort[] values)
        {
            if (_simulationMode)
            {
                await Task.Delay(10);
                for (int i = 0; i < values.Length && (startAddress + i) < _simulatedHoldingRegisters.Length; i++)
                {
                    _simulatedHoldingRegisters[startAddress + i] = values[i];
                }
                return true;
            }

            if (!_isConnected)
                throw new InvalidOperationException("Not connected to Modbus server");

            byte[] request = BuildWriteMultipleRegistersRequest(startAddress, values);
            byte[] response = await SendRequestAsync(request);

            return response != null && response.Length >= 12;
        }

        #endregion

        #region Request Building

        private byte[] BuildReadRequest(byte functionCode, ushort startAddress, ushort quantity)
        {
            _transactionId++;
            byte[] request = new byte[12];

            request[0] = (byte)(_transactionId >> 8);
            request[1] = (byte)(_transactionId & 0xFF);
            request[2] = 0x00;
            request[3] = 0x00;
            request[4] = 0x00;
            request[5] = 0x06;
            request[6] = UNIT_ID;
            request[7] = functionCode;
            request[8] = (byte)(startAddress >> 8);
            request[9] = (byte)(startAddress & 0xFF);
            request[10] = (byte)(quantity >> 8);
            request[11] = (byte)(quantity & 0xFF);

            return request;
        }

        private byte[] BuildWriteSingleRegisterRequest(ushort address, ushort value)
        {
            _transactionId++;
            byte[] request = new byte[12];

            request[0] = (byte)(_transactionId >> 8);
            request[1] = (byte)(_transactionId & 0xFF);
            request[2] = 0x00;
            request[3] = 0x00;
            request[4] = 0x00;
            request[5] = 0x06;
            request[6] = UNIT_ID;
            request[7] = FUNC_WRITE_SINGLE_REGISTER;
            request[8] = (byte)(address >> 8);
            request[9] = (byte)(address & 0xFF);
            request[10] = (byte)(value >> 8);
            request[11] = (byte)(value & 0xFF);

            return request;
        }

        private byte[] BuildWriteSingleCoilRequest(ushort address, bool value)
        {
            _transactionId++;
            byte[] request = new byte[12];

            request[0] = (byte)(_transactionId >> 8);
            request[1] = (byte)(_transactionId & 0xFF);
            request[2] = 0x00;
            request[3] = 0x00;
            request[4] = 0x00;
            request[5] = 0x06;
            request[6] = UNIT_ID;
            request[7] = FUNC_WRITE_SINGLE_COIL;
            request[8] = (byte)(address >> 8);
            request[9] = (byte)(address & 0xFF);
            request[10] = (byte)(value ? 0xFF : 0x00);
            request[11] = 0x00;

            return request;
        }

        private byte[] BuildWriteMultipleRegistersRequest(ushort startAddress, ushort[] values)
        {
            _transactionId++;
            int byteCount = values.Length * 2;
            byte[] request = new byte[13 + byteCount];

            request[0] = (byte)(_transactionId >> 8);
            request[1] = (byte)(_transactionId & 0xFF);
            request[2] = 0x00;
            request[3] = 0x00;
            request[4] = (byte)((7 + byteCount) >> 8);
            request[5] = (byte)((7 + byteCount) & 0xFF);
            request[6] = UNIT_ID;
            request[7] = FUNC_WRITE_MULTIPLE_REGISTERS;
            request[8] = (byte)(startAddress >> 8);
            request[9] = (byte)(startAddress & 0xFF);
            request[10] = (byte)(values.Length >> 8);
            request[11] = (byte)(values.Length & 0xFF);
            request[12] = (byte)byteCount;

            for (int i = 0; i < values.Length; i++)
            {
                request[13 + i * 2] = (byte)(values[i] >> 8);
                request[14 + i * 2] = (byte)(values[i] & 0xFF);
            }

            return request;
        }

        #endregion

        #region Communication

        private async Task<byte[]> SendRequestAsync(byte[] request)
        {
            lock (_lock)
            {
                if (!_isConnected || _stream == null)
                    return null;
            }

            try
            {
                await _stream.WriteAsync(request, 0, request.Length);

                byte[] header = new byte[MODBUS_TCP_HEADER_SIZE];
                int bytesRead = await _stream.ReadAsync(header, 0, MODBUS_TCP_HEADER_SIZE);

                if (bytesRead < MODBUS_TCP_HEADER_SIZE)
                    return null;

                int dataLength = (header[4] << 8) | header[5];
                byte[] data = new byte[dataLength - 1];
                bytesRead = await _stream.ReadAsync(data, 0, data.Length);

                byte[] response = new byte[MODBUS_TCP_HEADER_SIZE + data.Length];
                Array.Copy(header, 0, response, 0, MODBUS_TCP_HEADER_SIZE);
                Array.Copy(data, 0, response, MODBUS_TCP_HEADER_SIZE, data.Length);

                return response;
            }
            catch (Exception ex)
            {
                OnErrorOccurred($"Communication error: {ex.Message}");
                Disconnect();
                return null;
            }
        }

        #endregion

        #region Simulation Helpers

        public void SetSimulatedHoldingRegister(ushort address, ushort value)
        {
            if (_simulationMode && address < _simulatedHoldingRegisters.Length)
            {
                _simulatedHoldingRegisters[address] = value;
            }
        }

        public void SetSimulatedInputRegister(ushort address, ushort value)
        {
            if (_simulationMode && address < _simulatedInputRegisters.Length)
            {
                _simulatedInputRegisters[address] = value;
            }
        }

        public void SetSimulatedCoil(ushort address, bool value)
        {
            if (_simulationMode && address < _simulatedCoils.Length)
            {
                _simulatedCoils[address] = value;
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
                Disconnect();
            }

            _disposed = true;
        }

        ~ModbusClient()
        {
            Dispose(false);
        }

        #endregion
    }
}
