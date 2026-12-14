using System.Windows.Input;

namespace RemoteDeck.Services;

public static class KeySymMapper
{
    public static uint ToKeySym(Key key, bool shiftPressed)
    {
        return key switch
        {
            Key.Back => 0xff08,
            Key.Tab => 0xff09,
            Key.Return => 0xff0d,
            Key.Escape => 0xff1b,
            Key.Insert => 0xff63,
            Key.Delete => 0xffff,
            Key.Home => 0xff50,
            Key.End => 0xff57,
            Key.PageUp => 0xff55,
            Key.PageDown => 0xff56,
            Key.Left => 0xff51,
            Key.Up => 0xff52,
            Key.Right => 0xff53,
            Key.Down => 0xff54,
            Key.F1 => 0xffbe,
            Key.F2 => 0xffbf,
            Key.F3 => 0xffc0,
            Key.F4 => 0xffc1,
            Key.F5 => 0xffc2,
            Key.F6 => 0xffc3,
            Key.F7 => 0xffc4,
            Key.F8 => 0xffc5,
            Key.F9 => 0xffc6,
            Key.F10 => 0xffc7,
            Key.F11 => 0xffc8,
            Key.F12 => 0xffc9,
            Key.LeftShift => 0xffe1,
            Key.RightShift => 0xffe2,
            Key.LeftCtrl => 0xffe3,
            Key.RightCtrl => 0xffe4,
            Key.LeftAlt => 0xffe9,
            Key.RightAlt => 0xffea,
            Key.LWin => 0xffeb,
            Key.RWin => 0xffec,
            Key.CapsLock => 0xffe5,
            Key.NumLock => 0xff7f,
            Key.Scroll => 0xff14,
            Key.PrintScreen => 0xff61,
            Key.Pause => 0xff13,
            Key.Space => 0x0020,
            >= Key.A and <= Key.Z => (uint)((shiftPressed ? 'A' : 'a') + (key - Key.A)),
            >= Key.D0 and <= Key.D9 => MapDigit(key - Key.D0, shiftPressed),
            >= Key.NumPad0 and <= Key.NumPad9 => (uint)('0' + (key - Key.NumPad0)),
            Key.OemMinus => (uint)(shiftPressed ? '_' : '-'),
            Key.OemPlus => (uint)(shiftPressed ? '+' : '='),
            Key.OemOpenBrackets => (uint)(shiftPressed ? '{' : '['),
            Key.OemCloseBrackets => (uint)(shiftPressed ? '}' : ']'),
            Key.OemPipe => (uint)(shiftPressed ? '|' : '\\'),
            Key.OemSemicolon => (uint)(shiftPressed ? ':' : ';'),
            Key.OemQuotes => (uint)(shiftPressed ? '"' : '\''),
            Key.OemComma => (uint)(shiftPressed ? '<' : ','),
            Key.OemPeriod => (uint)(shiftPressed ? '>' : '.'),
            Key.OemQuestion => (uint)(shiftPressed ? '?' : '/'),
            Key.OemTilde => (uint)(shiftPressed ? '~' : '`'),
            Key.Multiply => 0xffaa,
            Key.Add => 0xffab,
            Key.Subtract => 0xffad,
            Key.Decimal => 0xffae,
            Key.Divide => 0xffaf,
            _ => 0
        };
    }

    private static uint MapDigit(int digit, bool shift)
    {
        if (!shift) return (uint)('0' + digit);
        return digit switch
        {
            0 => ')',
            1 => '!',
            2 => '@',
            3 => '#',
            4 => '$',
            5 => '%',
            6 => '^',
            7 => '&',
            8 => '*',
            9 => '(',
            _ => (uint)('0' + digit)
        };
    }
}
