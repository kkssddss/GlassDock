namespace GlassDock.Shell;

/// <summary>An axis-aligned rectangle in device pixels.</summary>
public readonly record struct Box(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public float CenterX => X + W / 2;
    public float CenterY => Y + H / 2;
}
