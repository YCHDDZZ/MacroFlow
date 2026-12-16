using System.Globalization;
using System.Text;

namespace MacroFlow.Core.Abstractions;

/// <summary>全局热键定义（Win32 修饰符语义）。</summary>
public sealed record HotkeyDefinition(uint Modifiers, int VirtualKey)
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    public const int VkPause = 0x13;

    public static HotkeyDefinition Pause { get; } = new(0, VkPause);

    public static HotkeyDefinition Empty { get; } = new(0, 0);

    public bool IsEmpty => VirtualKey == 0;

    public string Display
    {
        get
        {
            if (IsEmpty)
            {
                return "未设置";
            }

            var builder = new StringBuilder();
            if ((Modifiers & ModControl) != 0)
            {
                builder.Append("Ctrl+");
            }

            if ((Modifiers & ModShift) != 0)
            {
                builder.Append("Shift+");
            }

            if ((Modifiers & ModAlt) != 0)
            {
                builder.Append("Alt+");
            }

            if ((Modifiers & ModWin) != 0)
            {
                builder.Append("Win+");
            }

            builder.Append(KeyName(VirtualKey));
            return builder.ToString();
        }
    }

    /// <summary>解析 "Ctrl+Shift+Alt+P" 形式的文本；无法解析时返回 null。</summary>
    public static HotkeyDefinition? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return null;
        }

        uint modifiers = 0;
        var keyPart = string.Empty;

        foreach (var part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= ModControl;
                    break;
                case "shift":
                    modifiers |= ModShift;
                    break;
                case "alt":
                    modifiers |= ModAlt;
                    break;
                case "win":
                case "meta":
                case "windows":
                    modifiers |= ModWin;
                    break;
                default:
                    if (keyPart.Length > 0)
                    {
                        return null;
                    }

                    keyPart = part;
                    break;
            }
        }

        if (keyPart.Length == 0)
        {
            return null;
        }

        var vk = ParseVirtualKey(keyPart);
        return vk == 0 ? null : new HotkeyDefinition(modifiers, vk);
    }

    public static int ParseVirtualKey(string token)
    {
        var upper = token.ToUpperInvariant();
        if (upper.Length == 1)
        {
            var ch = upper[0];
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                return ch;
            }
        }

        if (upper.StartsWith('F') && int.TryParse(upper.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fn) &&
            fn is >= 1 and <= 24)
        {
            return 0x70 + fn - 1;
        }

        return upper switch
        {
            "PAUSE" or "BREAK" => 0x13,
            "ESC" or "ESCAPE" => 0x1B,
            "SPACE" => 0x20,
            "TAB" => 0x09,
            "ENTER" or "RETURN" => 0x0D,
            "BACKSPACE" => 0x08,
            "INSERT" => 0x2D,
            "DELETE" or "DEL" => 0x2E,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PGUP" => 0x21,
            "PAGEDOWN" or "PGDN" => 0x22,
            "UP" => 0x26,
            "DOWN" => 0x28,
            "LEFT" => 0x25,
            "RIGHT" => 0x27,
            "PRINTSCREEN" or "PRTSC" => 0x2C,
            "SCROLLLOCK" => 0x91,
            "NUMLOCK" => 0x90,
            "CAPSLOCK" => 0x14,
            "`" or "OEM3" => 0xC0,
            "-" or "OEM_MINUS" => 0xBD,
            "=" or "OEM_PLUS" => 0xBB,
            "[" or "OEM4" => 0xDB,
            "]" or "OEM6" => 0xDD,
            "\\" or "OEM5" => 0xDC,
            ";" or "OEM1" => 0xBA,
            "'" or "OEM7" => 0xDE,
            "," or "OEM_COMMA" => 0xBC,
            "." or "OEM_PERIOD" => 0xBE,
            "/" or "OEM2" => 0xBF,
            _ => 0
        };
    }

    public static string KeyName(int vk)
    {
        if (vk is >= 0x41 and <= 0x5A)
        {
            return ((char)vk).ToString();
        }

        if (vk is >= 0x30 and <= 0x39)
        {
            return ((char)vk).ToString();
        }

        if (vk is >= 0x70 and <= 0x87)
        {
            return $"F{vk - 0x70 + 1}";
        }

        return vk switch
        {
            0x13 => "Pause",
            0x1B => "Esc",
            0x20 => "Space",
            0x09 => "Tab",
            0x0D => "Enter",
            0x08 => "Backspace",
            0x2D => "Insert",
            0x2E => "Delete",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x26 => "Up",
            0x28 => "Down",
            0x25 => "Left",
            0x27 => "Right",
            0x2C => "PrintScreen",
            0x91 => "ScrollLock",
            0x90 => "NumLock",
            0x14 => "CapsLock",
            _ => $"0x{vk:X2}"
        };
    }
}
