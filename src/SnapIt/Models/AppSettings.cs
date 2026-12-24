using System.Text.Json.Serialization;
using SnapIt.Native;

namespace SnapIt.Models;

public sealed class AppSettings
{
    public uint HotkeyModifiers { get; set; } = Win32.MOD_CONTROL | Win32.MOD_SHIFT;
    public int HotkeyKey { get; set; } = (int)Keys.X;

    public string DefaultSaveFolder { get; set; } = GetDefaultPicturesFolder();
    public string DefaultImageFormat { get; set; } = "png";
    public bool StartWithWindows { get; set; } = false;

    public int AnnotationColorArgb { get; set; } = Color.FromArgb(239, 68, 68).ToArgb();
    public float StrokeWidth { get; set; } = 3f;
    public float FontSize { get; set; } = 16f;

    [JsonIgnore]
    public Keys HotkeyKeyEnum => (Keys)HotkeyKey;

    [JsonIgnore]
    public Color AnnotationColor
    {
        get => Color.FromArgb(AnnotationColorArgb);
        set => AnnotationColorArgb = value.ToArgb();
    }

    public string FormatHotkeyDisplay()
    {
        var parts = new List<string>();
        if ((HotkeyModifiers & Win32.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((HotkeyModifiers & Win32.MOD_ALT) != 0) parts.Add("Alt");
        if ((HotkeyModifiers & Win32.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((HotkeyModifiers & Win32.MOD_WIN) != 0) parts.Add("Win");

        string keyName = HotkeyKeyEnum switch
        {
            Keys.PrintScreen => "PrintScreen",
            Keys.Oemtilde => "`",
            Keys.OemMinus => "-",
            Keys.Oemplus => "=",
            _ => HotkeyKeyEnum.ToString()
        };

        parts.Add(keyName);
        return string.Join(" + ", parts);
    }

    public AppSettings Clone() => new()
    {
        HotkeyModifiers = HotkeyModifiers,
        HotkeyKey = HotkeyKey,
        DefaultSaveFolder = DefaultSaveFolder,
        DefaultImageFormat = DefaultImageFormat,
        StartWithWindows = StartWithWindows,
        AnnotationColorArgb = AnnotationColorArgb,
        StrokeWidth = StrokeWidth,
        FontSize = FontSize
    };

    public static string GetDefaultPicturesFolder()
    {
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(pictures))
        {
            pictures = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        }

        return Path.Combine(pictures, "SnapIt");
    }
}
