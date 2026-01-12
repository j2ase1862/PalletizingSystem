using System;
using System.Windows.Input;
using System.Windows.Media;

namespace PalletControl.ViewModel
{
    public class IoChannelViewModel : ViewModelBase
    {
        private int _channelNumber;
        private string _name;
        private bool _state;
        private bool _isOutput;
        private bool _isEnabled = true;

        public int ChannelNumber
        {
            get => _channelNumber;
            set => SetProperty(ref _channelNumber, value);
        }

        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        public bool State
        {
            get => _state;
            set
            {
                if (SetProperty(ref _state, value))
                {
                    OnPropertyChanged(nameof(StateBrush));
                    OnPropertyChanged(nameof(StateText));
                }
            }
        }

        public bool IsOutput
        {
            get => _isOutput;
            set => SetProperty(ref _isOutput, value);
        }

        public bool IsEnabled
        {
            get => _isEnabled;
            set => SetProperty(ref _isEnabled, value);
        }

        public Brush StateBrush => State ? Brushes.LimeGreen : Brushes.Gray;

        public string StateText => State ? "ON" : "OFF";

        public ICommand ToggleCommand { get; set; }

        public IoChannelViewModel(int channelNumber, bool isOutput, string name = null)
        {
            _channelNumber = channelNumber;
            _isOutput = isOutput;
            _name = name ?? $"CH{channelNumber}";
        }
    }
}
