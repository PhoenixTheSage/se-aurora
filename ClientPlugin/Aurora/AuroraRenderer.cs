using System;
using ClientPlugin.Anomaly;
using VRageMath;
using VRage.Utils;

namespace ClientPlugin.Aurora;

/// <summary>
/// Uniforms for the Anomaly AfterAtmosphere fullscreen program.
/// Does not compile or draw; Anomaly owns the pass.
/// The game thread only calls <see cref="Publish"/>. <see cref="PushUniforms"/> runs in
/// Anomaly's pass callback and nowhere else: the host holds its program lock and an open
/// renderer frame there, so host calls from another thread under our locks deadlock.
/// </summary>
public static class AuroraRenderer
{
    static volatile AuroraSnapshot snapshot;
    static volatile bool renderFailed;
    static string lastFailure;
    static string lastSkip = "waiting for an eligible world snapshot";
    public static string Status => renderFailed ? "failed: " + lastFailure : lastSkip;
    static readonly float[] DisabledUniforms = new float[36];

    public static void Publish(AuroraSnapshot value)
    {
        snapshot = value;
        if (value == null)
        {
            lastSkip = "waiting for an eligible world snapshot";
            ResetFailure();
        }
    }

    public static void ResetFailure() { renderFailed = false; lastFailure = null; }

    public static void PushUniforms()
    {
        if (renderFailed)
            return;
        try
        {
            PushUniformsCore();
        }
        catch (Exception e)
        {
            // The host must still see genuine DXGI/device-loss exceptions.
            if (RenderTraceBind.IsLostDevice(e))
                throw;
            lastFailure = e.GetBaseException().Message;
            renderFailed = true;
            try { DisablePass(); }
            catch (Exception cleanup)
            {
                if (RenderTraceBind.IsLostDevice(cleanup))
                    throw;
            }
            MyLog.Default.Error($"{Plugin.Name}: render setup failed; disabled until session/device recovery: {e}");
            RenderTraceBind.Dump("Aurora.PushUniforms", e);
        }
    }

    static void DisablePass()
    {
        // Disable first, even if clearing stale uniforms subsequently fails.
        AnomalyBridge.SetPassEnabled(false);
        AnomalyBridge.SetUniforms(DisabledUniforms);
    }

    static void PushUniformsCore()
    {
        var snap = snapshot;
        var config = Config.Current;
        if (snap == null || !config.Enabled)
        {
            lastSkip = !config.Enabled ? "disabled in settings" : "waiting for an eligible atmospheric planet";
            DisablePass();
            return;
        }

        float night = ComputeNightFactor(snap, config);
        float distance = ComputeDistanceFade(snap);
        float fadeFactor = night * distance;
        if (fadeFactor <= 0f)
        {
            lastSkip = night <= 0f ? "hidden by Night only (sunlit camera)" : "outside distance fade range";
            DisablePass();
            return;
        }

        if (!AuroraTextures.EnsureCreated(config))
        {
            lastSkip = "waiting for CPU noise textures";
            DisablePass();
            return;
        }
        if (!AnomalyBridge.PublishTextures() ||
            !AnomalyBridge.SetUniforms(PackConstants(snap, config, fadeFactor)) ||
            !AnomalyBridge.SetPassEnabled(true))
            throw new InvalidOperationException("Anomaly rejected Aurora render setup");
        lastSkip = "textures and uniforms submitted to Anomaly";
    }

    static float ComputeNightFactor(AuroraSnapshot snap, Config config)
    {
        if (!config.NightOnly)
            return 1f;

        // Cheap whole-pass gate. The shader still occults per sample so a
        // terminator view cannot IsolatedAdd the sunlit disk.
        var up = (Vector3)Vector3D.Normalize(
            AnomalyScene.Camera() - snap.PlanetCenter);
        var dirToSun = -AnomalyScene.SunLightDirection();
        float elevation = up.Dot(dirToSun);
        return MathHelper.Clamp((0.05f - elevation) / 0.20f, 0f, 1f);
    }

    static float ComputeDistanceFade(AuroraSnapshot snap)
    {
        float distance = (float)(AnomalyScene.Camera() - snap.PlanetCenter).Length();
        if (distance <= snap.FadeStartDistance)
            return 1f;
        return MathHelper.Clamp(
            (snap.FadeEndDistance - distance) / Math.Max(snap.FadeEndDistance - snap.FadeStartDistance, 1f),
            0f, 1f);
    }

    static Vector3 ComputeMagneticAxis(Vector3 pole, float tiltDegrees)
    {
        if (tiltDegrees <= 0f)
            return pole;

        var dirToSun = -AnomalyScene.SunLightDirection();
        var sunPerp = dirToSun - pole * pole.Dot(dirToSun);
        float length = sunPerp.Length();
        if (length < 1e-3f)
            return pole;
        sunPerp /= length;

        float tilt = MathHelper.ToRadians(tiltDegrees);
        return pole * (float)Math.Cos(tilt) - sunPerp * (float)Math.Sin(tilt);
    }

    static float[] PackConstants(AuroraSnapshot snap, Config config, float fadeFactor)
    {
        var centerRel = (Vector3)(snap.PlanetCenter - AnomalyScene.Camera());

        var pole = ComputeMagneticAxis(snap.PoleAxis, config.MagneticAxisTilt);
        var reference = Math.Abs(pole.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
        var tangent1 = Vector3.Normalize(Vector3.Cross(pole, reference));

        float halfWidth = config.LatitudeWidth * 0.5f;
        float latLo = MathHelper.ToRadians(MathHelper.Clamp(config.LatitudeCenter - halfWidth, 0f, 89.5f));
        float latHi = MathHelper.ToRadians(MathHelper.Clamp(config.LatitudeCenter + halfWidth, 1f, 89.9f));
        float sinLo = (float)Math.Sin(latLo);
        float sinHi = (float)Math.Sin(latHi);
        float feather = Math.Max((sinHi - sinLo) * 0.25f, 1e-4f);

        float density = Math.Max(config.PatternDensity, 0.01f);
        float tiling1 = 9f * density;
        float tiling2 = 10.5f * density;
        const float columnScale = 0.37f;

        double rate1X = 0.005 * density;
        double rate1Y = 0.002 * density;
        double rate2X = -0.0035 * density;
        double rate2Y = 0.0025 * density;

        double t = AnomalyScene.FrameSeconds() * config.AnimationSpeed;
        float Frac(double v) => (float)(v - Math.Floor(v));
        float coverage = MathHelper.Clamp(config.Coverage, 0f, 1f);
        float patchThreshold = 0.9f - 0.8f * coverage;
        float hdrLift = AnomalyBridge.HasDisplayTenant
            ? MathHelper.Clamp(config.HdrLift, 1f, 16f)
            : 1f;

        return new[]
        {
            centerRel.X, centerRel.Y, centerRel.Z, snap.InnerRadius,
            pole.X, pole.Y, pole.Z, snap.OuterRadius,
            tangent1.X, tangent1.Y, tangent1.Z, sinLo,
            sinHi, feather, tiling1, tiling2,
            Frac(t * rate1X), Frac(t * rate1Y), Frac(t * rate2X), Frac(t * rate2Y),
            Frac(t * rate1X * columnScale), Frac(t * rate1Y * columnScale), tiling1 * columnScale,
            config.Intensity * snap.DensityFactor * hdrLift,
            Math.Min(config.StepCount, Config.MaxRaymarchSteps), fadeFactor, patchThreshold, config.GroundLight,
            Frac(t * 0.0016), Frac(t * -0.0007), Frac(t * -0.0011), Frac(t * 0.0009),
            // Uniform8: contrast, NightOnly (per-sample sun occultation), hill radius.
            Math.Max(config.Contrast, 1f), config.NightOnly ? 1f : 0f, snap.SurfaceRadius,
            AnomalyBridge.VelocityDistanceScale,
        };
    }
}
