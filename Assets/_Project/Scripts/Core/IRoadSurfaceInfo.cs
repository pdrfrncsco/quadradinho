namespace Quadradinho.Core
{
    /// <summary>
    /// Decoupled read-only road surface contract consumed by vehicle physics and fuel telemetry
    /// without creating an assembly reference cycle back to <c>Quadradinho.World</c>.
    /// </summary>
    public interface IRoadSurfaceInfo
    {
        bool IsDegradedOrUnpaved { get; }
        float RollingResistanceMultiplier { get; }
        float SuspensionWearMultiplier { get; }
    }
}
