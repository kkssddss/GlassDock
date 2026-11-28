using System.Numerics;
using GlassDock.Graphics;

namespace GlassDock.Shell;

/// <summary>
/// What the aquarium style shows behind the Dock, in the tank's own window (<see cref="Parts.Tank"/>):
/// the drawn fish tank (<see cref="Aquarium"/>), or the sea with DAVE THE DIVER's fish (<see cref="DaveSea"/>)
/// when that art was built in.
/// </summary>
public interface ITankScene : IDisposable
{
    /// <summary>Where it draws, with room for its shadow.</summary>
    Box Area { get; }

    /// <summary>What it covers, for the window's region (which takes clicks and clips drawing).</summary>
    IEnumerable<Box> Covered { get; }

    /// <summary>Moves things along; true when it wants a new frame.</summary>
    bool Tick(float dt, Canvas c, Box box, float s);

    void Draw(Canvas c);

    /// <summary>A click in the water: the fish near it dart away.</summary>
    void Poke(Vector2 at);

    /// <summary>How bright it is at a box on the screen now (0..1), for the Dock's text over it; null when it can't tell.</summary>
    float? LightAt(Box box) => null;

    /// <summary>How bright it is on the whole, all the way round its loop (0..1): one steady answer for the Dock's ink; null when it can't tell.</summary>
    float? AverageLight => null;
}
