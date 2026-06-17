using System;
using System.Drawing;
using System.Windows;
using System.Windows.Forms;

namespace TeamIntercom.Services
{
    public class TrayService : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly Window _mainWindow;
        private IntPtr _iconHandle = IntPtr.Zero;

        public event Action? OnOpenRequested;
        public event Action? OnExitRequested;
        public event Action<bool>? OnMuteToggled;

        private bool _isMuted = false;

        public TrayService(Window mainWindow)
        {
            _mainWindow = mainWindow;

            _notifyIcon = new NotifyIcon
            {
                Text = "LocalNet Walkie-Talkie",
                Visible = true
            };

            // Set tray icon from logo.png if available, fallback to default system icon
            try
            {
                string logoPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logo.png");
                if (!System.IO.File.Exists(logoPath))
                {
                    logoPath = "logo.png";
                }

                if (System.IO.File.Exists(logoPath))
                {
                    using (var bitmap = new Bitmap(logoPath))
                    {
                        _iconHandle = bitmap.GetHicon();
                        _notifyIcon.Icon = Icon.FromHandle(_iconHandle);
                    }
                }
                else
                {
                    _notifyIcon.Icon = SystemIcons.Application;
                }
            }
            catch
            {
                _notifyIcon.Icon = SystemIcons.Application;
            }

            _notifyIcon.DoubleClick += (s, e) => RestoreWindow();

            var contextMenu = new ContextMenuStrip();

            var openItem = new ToolStripMenuItem("Open Intercom");
            openItem.Click += (s, e) => RestoreWindow();
            contextMenu.Items.Add(openItem);

            var muteItem = new ToolStripMenuItem("Mute Incoming Audio");
            muteItem.Click += (s, e) =>
            {
                _isMuted = !_isMuted;
                muteItem.Checked = _isMuted;
                OnMuteToggled?.Invoke(_isMuted);

                string message = _isMuted ? "Incoming audio muted." : "Incoming audio unmuted.";
                ShowNotification("Mute Status", message);
            };
            contextMenu.Items.Add(muteItem);

            contextMenu.Items.Add(new ToolStripSeparator());

            var exitItem = new ToolStripMenuItem("Exit Application");
            exitItem.Click += (s, e) => OnExitRequested?.Invoke();
            contextMenu.Items.Add(exitItem);

            _notifyIcon.ContextMenuStrip = contextMenu;
        }

        public void RestoreWindow()
        {
            _mainWindow.Dispatcher.Invoke(() =>
            {
                _mainWindow.Show();
                if (_mainWindow.WindowState == WindowState.Minimized)
                {
                    _mainWindow.WindowState = WindowState.Normal;
                }
                _mainWindow.Activate();
                OnOpenRequested?.Invoke();
            });
        }

        public void ShowNotification(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
        {
            try
            {
                _notifyIcon.ShowBalloonTip(3000, title, text, icon);
            }
            catch
            {
                // Ignore balloon notification exceptions
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public void Dispose()
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();

            if (_iconHandle != IntPtr.Zero)
            {
                try
                {
                    DestroyIcon(_iconHandle);
                }
                catch
                {
                    // Ignore GDI release errors
                }
                _iconHandle = IntPtr.Zero;
            }
        }
    }
}
