using System.Diagnostics;
using SnapIt.Models;
using SnapIt.Services;

namespace SnapIt.UI;

public sealed class TrayAppContext : ApplicationContext
{
    private readonly NotifyIcon _trayIcon;
    private readonly Icon _appIcon;
    private readonly HotkeyService _hotkeyService;
    private readonly ToolStripMenuItem _captureItem;

    private AppSettings _settings;
    private CaptureOverlayForm? _activeOverlay;
    private SettingsForm? _activeSettingsForm;

    public TrayAppContext()
    {
        _settings = SettingsService.Load();
        _appIcon = IconFactory.CreateAppIcon(32);

        _captureItem = new ToolStripMenuItem("Take Screenshot", null, (_, _) => StartCapture())
        {
            Font = new Font("Segoe UI", 9f, FontStyle.Bold)
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_captureItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open Save Folder", null, (_, _) => OpenSaveFolder());
        menu.Items.Add("Settings...", null, (_, _) => ShowSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit SnapIt", null, (_, _) => ExitApplication());

        _trayIcon = new NotifyIcon
        {
            Icon = _appIcon,
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.MouseClick += OnTrayIconClick;

        _hotkeyService = new HotkeyService();
        _hotkeyService.HotkeyPressed += (_, _) => StartCapture();

        ApplyHotkey(showWarningOnFailure: true);
        UpdateTrayLabels();
    }

    private void OnTrayIconClick(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            StartCapture();
        }
    }

    private void ApplyHotkey(bool showWarningOnFailure)
    {
        bool ok = _hotkeyService.Register(_settings.HotkeyModifiers, _settings.HotkeyKeyEnum);
        if (!ok && showWarningOnFailure)
        {
            string hotkeyText = _settings.FormatHotkeyDisplay();
            string tip = _settings.HotkeyKeyEnum == Keys.PrintScreen
                ? $"Could not register {hotkeyText} (Windows Snipping Tool may own it). Disable 'Use the Print screen key to open screen capture' in Windows Settings, or set a custom hotkey in SnapIt Settings."
                : $"Could not register hotkey {hotkeyText}. Another app may be using it. You can change it in SnapIt Settings.";

            _trayIcon.ShowBalloonTip(5000, "SnapIt — Hotkey Unavailable", tip, ToolTipIcon.Warning);
        }
    }

    private void UpdateTrayLabels()
    {
        string hotkeyText = _settings.FormatHotkeyDisplay();
        _captureItem.ShortcutKeyDisplayString = hotkeyText;
        string tooltip = $"SnapIt ({hotkeyText})";
        _trayIcon.Text = tooltip.Length <= 63 ? tooltip : tooltip[..63];
    }

    private void StartCapture()
    {
        if (_activeOverlay is not null)
        {
            return;
        }

        // Capture desktop immediately before showing any window
        ScreenCaptureResult capture = ScreenCaptureService.CaptureVirtualScreen();

        var overlay = new CaptureOverlayForm(capture, _settings, _appIcon);
        _activeOverlay = overlay;

        overlay.FormClosed += (_, _) =>
        {
            _activeOverlay = null;
            SettingsService.Save(_settings);
            overlay.Dispose();
        };

        overlay.Show();
        overlay.Activate();
    }

    private void ShowSettings()
    {
        if (_activeSettingsForm is not null)
        {
            _activeSettingsForm.Activate();
            return;
        }

        // Unregister temporarily so the user can re-record the currently bound hotkey
        _hotkeyService.Unregister();

        using var form = new SettingsForm(_settings.Clone(), _appIcon);
        _activeSettingsForm = form;
        DialogResult result = form.ShowDialog();
        _activeSettingsForm = null;

        if (result == DialogResult.OK)
        {
            _settings = form.ResultSettings;
            SettingsService.Save(_settings);
        }

        ApplyHotkey(showWarningOnFailure: true);
        UpdateTrayLabels();
    }

    private void OpenSaveFolder()
    {
        try
        {
            string folder = string.IsNullOrWhiteSpace(_settings.DefaultSaveFolder)
                ? AppSettings.GetDefaultPicturesFolder()
                : _settings.DefaultSaveFolder;

            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo
            {
                FileName = folder,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch failures
        }
    }

    private void ExitApplication()
    {
        _activeOverlay?.Close();
        _hotkeyService.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _appIcon.Dispose();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hotkeyService.Dispose();
            _trayIcon.Dispose();
            _appIcon.Dispose();
        }
        base.Dispose(disposing);
    }
}
