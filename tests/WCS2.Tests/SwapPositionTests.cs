using System.Numerics;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-12: Verifies SwapPositionPrimitive.ComputeLookAngles so the caster faces the swapped
/// victim's new position cleanly across horizontal and vertical offsets.
/// </summary>
public sealed class SwapPositionTests
{
    [Fact]
    public void ComputeLookAngles_CardinalHorizontalDirections()
    {
        var (pPosX, yPosX) = SwapPositionPrimitive.ComputeLookAngles(Vector3.Zero, new Vector3(100, 0, 0));
        Assert.Equal(0f, pPosX, 2);
        Assert.Equal(0f, yPosX, 2);

        var (pPosY, yPosY) = SwapPositionPrimitive.ComputeLookAngles(Vector3.Zero, new Vector3(0, 100, 0));
        Assert.Equal(0f, pPosY, 2);
        Assert.Equal(90f, yPosY, 2);

        var (pNegX, yNegX) = SwapPositionPrimitive.ComputeLookAngles(Vector3.Zero, new Vector3(-100, 0, 0));
        Assert.Equal(0f, pNegX, 2);
        Assert.Equal(180f, MathF.Abs(yNegX), 2);

        var (pNegY, yNegY) = SwapPositionPrimitive.ComputeLookAngles(Vector3.Zero, new Vector3(0, -100, 0));
        Assert.Equal(0f, pNegY, 2);
        Assert.Equal(-90f, yNegY, 2);
    }

    [Fact]
    public void ComputeLookAngles_ElevationSignAndClamp()
    {
        // Target above caster -> negative pitch in Source 2 (looking up)
        var (pitchUp, _) = SwapPositionPrimitive.ComputeLookAngles(Vector3.Zero, new Vector3(100, 0, 100));
        Assert.Equal(-45f, pitchUp, 1);

        // Target below caster -> positive pitch in Source 2 (looking down)
        var (pitchDown, _) = SwapPositionPrimitive.ComputeLookAngles(Vector3.Zero, new Vector3(100, 0, -100));
        Assert.Equal(45f, pitchDown, 1);

        // Straight above/below clamped to [-89, 89]
        var (clampedUp, _) = SwapPositionPrimitive.ComputeLookAngles(Vector3.Zero, new Vector3(0, 0, 500));
        Assert.Equal(-89f, clampedUp, 2);

        // Coincident origins stay finite (0, 0)
        var (zeroPitch, zeroYaw) = SwapPositionPrimitive.ComputeLookAngles(Vector3.Zero, Vector3.Zero);
        Assert.Equal(0f, zeroPitch);
        Assert.Equal(0f, zeroYaw);
    }
}
