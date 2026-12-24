using SnapIt.Models;
using SnapIt.Native;

namespace SnapIt.UI;

public sealed class SettingsForm : Form
{
    private readonly TextBox _hotkeyBox;
    private readonly TextBox _folderBox;
    private readonly ComboBox _formatCombo;
    private readonly CheckBox _startupCheck;

    private uint _recordedModifiers;
    private Keys _recordedKey;

    public AppSettings ResultSettings { get; }

    public SettingsForm(AppSettings settings, Icon appIcon)
    {
        ResultSettings = settings;
        _recordedModifiers = settings.HotkeyModifiers;
        _recordedKey = settings.HotkeyKeyEnum;

        Text = "SnapIt — Settings";
        Icon = appIcon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(460, 290);
        BackColor = Color.FromArgb(15, 23, 42);
        ForeColor = Color.FromArgb(241, 245, 249);
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);

        int pad = 20;
        int y = 18;

        // Hotkey section
        var hotkeyLabel = new Label
        {
            Text = "Capture Hotkey (click box and press a key or combo):",
            Location = new Point(pad, y),
            AutoSize = true,
            ForeColor = Color.FromArgb(203, 213, 225)
        };
        Controls.Add(hotkeyLabel);
        y += 24;

        _hotkeyBox = new TextBox
        {
            Location = new Point(pad, y),
            Size = new Size(295, 28),
            ReadOnly = true,
            Text = ResultSettings.FormatHotkeyDisplay(),
            BackColor = Color.FromArgb(30, 41, 59),
            ForeColor = Color.FromArgb(56, 189, 248),
            BorderStyle = BorderStyle.FixedSingle,
            TextAlign = HorizontalAlignment.Center,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Point)
        };
        _hotkeyBox.KeyDown += OnHotkeyKeyDown;
        _hotkeyBox.KeyUp += OnHotkeyKeyUp;
        Controls.Add(_hotkeyBox);

        var resetHotkeyBtn = CreateFlatButton("Default", new Point(pad + 305, y - 1), new Size(115, 28), isAccent: false);
        resetHotkeyBtn.Click += (_, _) =>
        {
            _recordedModifiers = Win32.MOD_CONTROL | Win32.MOD_SHIFT;
            _recordedKey = Keys.X;
            RefreshHotkeyPreview();
        };
        Controls.Add(resetHotkeyBtn);
        y += 44;

        // Save folder section
        var folderLabel = new Label
        {
            Text = "Default Save Folder:",
            Location = new Point(pad, y),
            AutoSize = true,
            ForeColor = Color.FromArgb(203, 213, 225)
        };
        Controls.Add(folderLabel);
        y += 24;

        _folderBox = new TextBox
        {
            Location = new Point(pad, y),
            Size = new Size(330, 28),
            Text = ResultSettings.DefaultSaveFolder,
            BackColor = Color.FromArgb(30, 41, 59),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        Controls.Add(_folderBox);

        var browseBtn = CreateFlatButton("Browse...", new Point(pad + 340, y - 1), new Size(80, 28), isAccent: false);
        browseBtn.Click += OnBrowseFolder;
        Controls.Add(browseBtn);
        y += 44;

        // Format section
        var formatLabel = new Label
        {
            Text = "Default Save Format:",
            Location = new Point(pad, y + 4),
            AutoSize = true,
            ForeColor = Color.FromArgb(203, 213, 225)
        };
        Controls.Add(formatLabel);

        _formatCombo = new ComboBox
        {
            Location = new Point(pad + 150, y),
            Size = new Size(120, 28),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(30, 41, 59),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        _formatCombo.Items.AddRange(new object[] { "PNG", "JPG" });
        _formatCombo.SelectedIndex = string.Equals(ResultSettings.DefaultImageFormat, "jpg", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        Controls.Add(_formatCombo);
        y += 42;

        // Startup checkbox
        _startupCheck = new CheckBox
        {
            Text = "Start SnapIt automatically when Windows starts",
            Location = new Point(pad, y),
            AutoSize = true,
            Checked = ResultSettings.StartWithWindows,
            ForeColor = Color.FromArgb(226, 232, 240)
        };
        Controls.Add(_startupCheck);
        y += 44;

        // Buttons
        var cancelBtn = CreateFlatButton("Cancel", new Point(ClientSize.Width - pad - 180, y), new Size(84, 32), isAccent: false);
        cancelBtn.DialogResult = DialogResult.Cancel;
        Controls.Add(cancelBtn);

        var saveBtn = CreateFlatButton("Save", new Point(ClientSize.Width - pad - 86, y), new Size(86, 32), isAccent: true);
        saveBtn.Click += OnSaveClick;
        Controls.Add(saveBtn);

        AcceptButton = saveBtn;
        CancelButton = cancelBtn;
    }

    private static Button CreateFlatButton(string text, Point location, Size size, bool isAccent)
    {
        var btn = new Button
        {
            Text = text,
            Location = location,
            Size = size,
            FlatStyle = FlatStyle.Flat,
            BackColor = isAccent ? Color.FromArgb(14, 165, 233) : Color.FromArgb(30, 41, 59),
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = isAccent ? Color.FromArgb(56, 189, 248) : Color.FromArgb(71, 85, 105);
        btn.FlatAppearance.BorderSize = 1;
        return btn;
    }

    private void OnHotkeyKeyDown(object? sender, KeyEventArgs e)
    {
        e.SuppressKeyPress = true;
        e.Handled = true;

        Keys key = e.KeyCode;
        if (IsModifierOnly(key))
        {
            return;
        }

        _recordedModifiers = ExtractModifiers(e);
        _recordedKey = key;
        RefreshHotkeyPreview();
    }

    private void OnHotkeyKeyUp(object? sender, KeyEventArgs e)
    {
        // Windows often delivers PrintScreen on KeyUp rather than KeyDown
        if (e.KeyCode == Keys.PrintScreen)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;
            _recordedModifiers = ExtractModifiers(e);
            _recordedKey = Keys.PrintScreen;
            RefreshHotkeyPreview();
        }
    }

    private static bool IsModifierOnly(Keys key) =>
        key is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey
            or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey
            or Keys.Menu or Keys.LMenu or Keys.RMenu
            or Keys.LWin or Keys.RWin;

    private static uint ExtractModifiers(KeyEventArgs e)
    {
        uint mods = Win32.MOD_NONE;
        if (e.Control) mods |= Win32.MOD_CONTROL;
        if (e.Alt) mods |= Win32.MOD_ALT;
        if (e.Shift) mods |= Win32.MOD_SHIFT;
        return mods;
    }

    private void RefreshHotkeyPreview()
    {
        ResultSettings.HotkeyModifiers = _recordedModifiers;
        ResultSettings.HotkeyKey = (int)_recordedKey;
        _hotkeyBox.Text = ResultSettings.FormatHotkeyDisplay();
    }

    private void OnBrowseFolder(object? sender, EventArgs e)
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choose default folder for saved screenshots",
            SelectedPath = Directory.Exists(_folderBox.Text)
                ? _folderBox.Text
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        };

        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _folderBox.Text = dlg.SelectedPath;
        }
    }

    private void OnSaveClick(object? sender, EventArgs e)
    {
        ResultSettings.HotkeyModifiers = _recordedModifiers;
        ResultSettings.HotkeyKey = (int)_recordedKey;
        ResultSettings.DefaultSaveFolder = string.IsNullOrWhiteSpace(_folderBox.Text)
            ? AppSettings.GetDefaultPicturesFolder()
            : _folderBox.Text.Trim();
        ResultSettings.DefaultImageFormat = _formatCombo.SelectedIndex == 1 ? "jpg" : "png";
        ResultSettings.StartWithWindows = _startupCheck.Checked;

        DialogResult = DialogResult.OK;
        Close();
    }
}
