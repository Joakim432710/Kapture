namespace Screenshotter.App;

/// <summary>A read-only text box that captures a key combo (modifiers + key) when focused, storing
/// it as RegisterHotKey-style MOD_* modifiers + virtual-key code.</summary>
public sealed class HotkeyBox : TextBox
{
    private const uint ModAlt = 0x0001, ModControl = 0x0002, ModShift = 0x0004;

    public uint Modifiers { get; private set; }
    public uint Vk { get; private set; }

    public HotkeyBox()
    {
        ReadOnly = true;
        ShortcutsEnabled = false;
        Cursor = Cursors.Default;
        Text = "(click and press keys)";
        Width = 170;
    }

    public void SetBinding(uint modifiers, uint vk)
    {
        Modifiers = modifiers;
        Vk = vk;
        Text = HotkeyFormat.Describe(modifiers, vk);
    }

    // Capture every key (including Tab/arrows) while focused so any combo can be bound.
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (Focused)
        {
            CaptureCombo(keyData);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.SuppressKeyPress = true;
        e.Handled = true;
        CaptureCombo(e.KeyData);
    }

    private void CaptureCombo(Keys keyData)
    {
        Keys key = keyData & Keys.KeyCode;
        if (key is Keys.None or Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
            return; // modifier-only press; wait for the real key
        if (key == Keys.Escape)
        {
            SetBinding(0, 0);
            return;
        }

        uint mods = 0;
        if ((keyData & Keys.Control) != 0) mods |= ModControl;
        if ((keyData & Keys.Shift) != 0) mods |= ModShift;
        if ((keyData & Keys.Alt) != 0) mods |= ModAlt;
        SetBinding(mods, (uint)key);
    }
}

public static class HotkeyFormat
{
    public static string Describe(uint modifiers, uint vk)
    {
        if (vk == 0) return "(none)";
        var parts = new List<string>();
        if ((modifiers & 0x0002) != 0) parts.Add("Ctrl");
        if ((modifiers & 0x0001) != 0) parts.Add("Alt");
        if ((modifiers & 0x0004) != 0) parts.Add("Shift");
        parts.Add(KeyName(vk));
        return string.Join(" + ", parts);
    }

    private static string KeyName(uint vk) =>
        vk is >= 0x30 and <= 0x5A ? ((char)vk).ToString() : ((Keys)vk).ToString();
}
