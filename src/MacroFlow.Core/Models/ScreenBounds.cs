namespace MacroFlow.Core.Models;

/// <summary>虚拟桌面边界与坐标归一化工具。</summary>
public sealed record ScreenBounds(int Left, int Top, int Width, int Height)
{
    public static ScreenBounds Default { get; } = new(0, 0, 1920, 1080);

    public int Right => Left + Math.Max(1, Width) - 1;

    public int Bottom => Top + Math.Max(1, Height) - 1;

    public int NormalizeX(int screenX)
    {
        var width = Math.Max(1, Width - 1);
        var value = (int)Math.Round((screenX - Left) * 65535.0 / width, MidpointRounding.AwayFromZero);
        return Math.Clamp(value, 0, 65535);
    }

    public int NormalizeY(int screenY)
    {
        var height = Math.Max(1, Height - 1);
        var value = (int)Math.Round((screenY - Top) * 65535.0 / height, MidpointRounding.AwayFromZero);
        return Math.Clamp(value, 0, 65535);
    }

    public int DenormalizeX(int normalizedX)
    {
        var width = Math.Max(1, Width - 1);
        return Left + (int)Math.Round(Math.Clamp(normalizedX, 0, 65535) * width / 65535.0);
    }

    public int DenormalizeY(int normalizedY)
    {
        var height = Math.Max(1, Height - 1);
        return Top + (int)Math.Round(Math.Clamp(normalizedY, 0, 65535) * height / 65535.0);
    }
}

/// <summary>录制参数。</summary>
public sealed record RecordingOptions
{
    public int MinMoveIntervalMs { get; init; } = 8;

    public int MovePixelThreshold { get; init; } = 2;

    public static RecordingOptions Default { get; } = new();
}
