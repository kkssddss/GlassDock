namespace GlassDock.Core;

/// <summary>
/// A damped spring; every animation in the shell is one of these, there are no
/// fixed durations or easing curves.
///   response      ~ seconds per oscillation (smaller = snappier)
///   dampingRatio  1 = no overshoot, below 1 bounces, above 1 is sluggish
/// Same parameters as SwiftUI's spring(response:dampingFraction:).
/// </summary>
public struct Spring
{
    public float Value, Velocity, Target;
    float stiffness, damping;
    readonly float epsilon;

    public Spring(float value, float response, float dampingRatio, float epsilon = 0.001f)
    {
        Value = Target = value;
        Velocity = 0;
        this.epsilon = epsilon;
        float r = MathF.Max(0.02f, response);
        float w = 2 * MathF.PI / r;
        stiffness = w * w;
        damping = 4 * MathF.PI * MathF.Max(0, dampingRatio) / r;
    }

    public readonly bool AtRest => Velocity == 0 && Value == Target;

    /// <summary>Advances dt seconds; returns true while still moving.</summary>
    public bool Step(float dt)
    {
        if (AtRest) return false;
        int n = Math.Max(1, (int)MathF.Ceiling(dt / 0.004f));   // small steps keep it stable
        float h = dt / n;
        for (int i = 0; i < n; i++)
        {
            float a = -stiffness * (Value - Target) - damping * Velocity;
            Velocity += a * h;
            Value += Velocity * h;
        }
        if (MathF.Abs(Value - Target) < epsilon && MathF.Abs(Velocity) < epsilon * 12)
        {
            Value = Target;
            Velocity = 0;
            return false;
        }
        return true;
    }

    public void Snap(float v) { Value = Target = v; Velocity = 0; }
    public void Kick(float velocity) => Velocity += velocity;
}
