using System.Windows;
using System.Windows.Media;
using Shima.Core;

namespace Shima.Rendering;

/// <summary>
/// Native 120fps, zero-steady-state-allocation WPF flowing-light + randomized micro-particle
/// rendering layer for Shima's 4 high-tier AI modes (<see cref="ModelTierKind"/>).
///
/// Architectural guarantees:
/// <list type="bullet">
///   <item><b>Zero outer/edge/border glows</b>: strictly clipped 1px inside neutral obsidian/frosted borders
///   (frozen G3 Squircle for Pill, 1px-inset circle/capsule for Orb, r=6 rounded rect for Popover rows);</item>
///   <item><b>0.00ms master-clock sync</b>: all washes, sweeps, and particle illumination crests read
///   <see cref="ModelTierFxClock"/> (<c>4.4s</c> shared Stopwatch epoch);</item>
///   <item><b>4 bespoke randomized particle styles per tier</b> (16 total), using <see cref="Random.Shared"/>
///   on spawn and organic lifecycle/edge respawn, with guaranteed 4-style coverage and typography-safe rails;</item>
///   <item><b>Zero BlurEffect, zero per-frame heap allocations, 0% CPU when ReducedMotion/idle/hidden</b>.</item>
/// </list>
/// </summary>
internal sealed class ModelTierFxLayer : FrameworkElement
{
    private const int MaxParticles = 18;
    private const double PillParticleScale = 1.0;
    private const double OrbParticleScale = 0.72;
    private const double RowParticleScale = 0.76;
    private const double BannerParticleScale = 0.82;

    // Static frozen unit geometries (built once per process, zero per-frame allocations)
    private static readonly StreamGeometry UnitGeminiStar = BuildUnitGeminiStar();
    private static readonly StreamGeometry UnitCrystalDiamond = BuildUnitDiamond(rx: 0.72, ry: 1.35);
    private static readonly StreamGeometry UnitEmberDiamond = BuildUnitDiamond(rx: 0.85, ry: 1.15);
    private static readonly StreamGeometry UnitCrescentArc = BuildUnitCrescentArc();

    // Exact Rev 5 style probability cumulative thresholds (matching fx-particles.js)
    private static ReadOnlySpan<double> StyleCdfFor(ModelTierKind tier) => tier switch
    {
        ModelTierKind.GeminiXHigh => [0.34, 0.60, 0.82, 1.00],
        ModelTierKind.GptPersist => [0.32, 0.60, 0.82, 1.00],
        ModelTierKind.GptUltra => [0.32, 0.58, 0.80, 1.00],
        ModelTierKind.GptMax => [0.34, 0.58, 0.82, 1.00],
        _ => [0.25, 0.50, 0.75, 1.00],
    };

    private struct FxParticle
    {
        public double X;
        public double Y;
        public double AnchorY;
        public int RailBand;
        public int Lane;
        public byte Style;
        public byte ColorIdx;
        public byte AltColorIdx;
        public double OrbitBaseAngle;
        public double OrbitRadiusFrac;
        public int OrbitTurns;
        public double Size;
        public double Angle;
        public double Spin;
        public double Phase;
        public int TwinkleHarmonic;
        public double AlphaBase;
        public double Vx;
        public double Vy;
        public double WaveAmp;
        public double WaveFreq;
        public double StreakLen;
        public double PairDist;
        public double Life;
        public double MaxLife;
    }

    private readonly FxParticle[] _particles = new FxParticle[MaxParticles];
    private readonly MatrixTransform[] _particleTransforms = new MatrixTransform[MaxParticles];
    private readonly TranslateTransform _originShift = new();
    private readonly MatrixTransform _sweepPrimaryTransform = new();
    private readonly MatrixTransform _sweepSecondaryTransform = new();
    private readonly TranslateTransform _washPanTransform = new();

    private ModelTierFxRole _role = ModelTierFxRole.Pill;
    private ModelTierKind _tier = ModelTierKind.None;
    private ModelTierKind _seededTier = ModelTierKind.None;
    private bool _lightSurface;
    private bool _staticOnly;
    private double _intensityScale = 1.0;
    private int _particleCount;
    private int _seedSalt;
    private int _seedCount;
    private int _sweepRenderCount;
    private bool _particlesSeeded;

    // Cached geometry clip (rebuilt ONLY when bounds/radius change, never on steady frames)
    private Rect _localBounds = new(0, 0, 220, 38);
    private double _clipRadius = 19.0;
    private Geometry? _cachedClip;
    private Rect _cachedClipBounds;
    private double _cachedClipRadius = -1.0;
    private double _orbBubbleWidth = 32.0;
    private double _bannerFieldWidth = 160.0;

    public ModelTierFxLayer()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);

        for (var i = 0; i < MaxParticles; i++)
            _particleTransforms[i] = new MatrixTransform();

        _seedSalt = Random.Shared.Next(1, int.MaxValue);
        SizeChanged += OnSelfSizeChanged;
    }

    public ModelTierFxRole Role
    {
        get => _role;
        set
        {
            if (_role == value) return;
            _role = value;
            _cachedClip = null;
            _particlesSeeded = false;
            _seededTier = ModelTierKind.None;
            InvalidateVisual();
        }
    }

    public ModelTierKind Tier => _tier;
    public bool IsLightSurface => _lightSurface;
    public bool IsStaticOnly => _staticOnly;
    public double IntensityScale => _intensityScale;
    internal int ParticleCountForTest => _tier == ModelTierKind.None ? 0 : _particleCount;
    internal int SeedCountForTest => _seedCount;
    internal int SweepRenderCountForTest => _sweepRenderCount;

    /// <summary>
    /// Fast background sweep bars/ribbons render ONLY inside expanded popover rows (<see cref="ModelTierFxRole.Row"/>).
    /// Outer compact surfaces (<see cref="ModelTierFxRole.Pill"/>, <see cref="ModelTierFxRole.Orb"/>, and
    /// <see cref="ModelTierFxRole.Banner"/>) keep serene ambient wash + randomized 4-variant particles + flowing
    /// iridescent typography with zero distracting fast background sweep flashes.
    /// </summary>
    internal static bool ShouldRenderSweepForRole(ModelTierFxRole role) => role == ModelTierFxRole.Row;

    public void Configure(
        ModelTierKind tier,
        bool lightSurface,
        bool staticOnly = false,
        double intensityScale = 1.0,
        int? deterministicSeedSalt = null)
    {
        var clampedScale = double.IsFinite(intensityScale) ? Math.Clamp(intensityScale, 0.0, 1.0) : 1.0;
        var tierChanged = _tier != tier;
        var lightChanged = _lightSurface != lightSurface;
        var staticChanged = _staticOnly != staticOnly;
        var scaleChanged = Math.Abs(_intensityScale - clampedScale) > 0.005;
        var seedChanged = deterministicSeedSalt is { } salt && salt != _seedSalt;

        if (!tierChanged && !lightChanged && !staticChanged && !scaleChanged && !seedChanged
            && (_tier == ModelTierKind.None || (_particlesSeeded && _seededTier == _tier)))
            return;

        _tier = tier;
        _lightSurface = lightSurface;
        _staticOnly = staticOnly;
        _intensityScale = clampedScale;
        if (deterministicSeedSalt is { } s) _seedSalt = s;

        // Preserve existing particles across brief None -> same-tier transitions and across
        // staticOnly / ReducedMotion toggles; only seed when entering a different active tier
        // or when an explicit deterministic seed salt changes.
        if (_tier != ModelTierKind.None
            && (!_particlesSeeded || _seededTier != _tier || seedChanged))
        {
            SeedParticles();
        }

        InvalidateVisual();
    }

    /// <summary>Updates Pill inner bounds (1px inset from neutral obsidian border) without triggering layout or re-seeding.</summary>
    public void SetPillBounds(Rect insetBounds, double insetRadius)
    {
        if (insetBounds.Width < 2.0 || insetBounds.Height < 2.0) return;
        var oldW = _localBounds.Width;
        var oldH = _localBounds.Height;
        var sizeChanged = Math.Abs(oldW - insetBounds.Width) > 0.05
            || Math.Abs(oldH - insetBounds.Height) > 0.05;
        var posChanged = Math.Abs(_localBounds.X - insetBounds.X) > 0.05
            || Math.Abs(_localBounds.Y - insetBounds.Y) > 0.05;
        var radiusChanged = Math.Abs(_clipRadius - insetRadius) > 0.1;

        if (!sizeChanged && !posChanged && !radiusChanged) return;

        _localBounds = insetBounds;
        _clipRadius = Math.Max(0.0, insetRadius);
        _cachedClip = null;

        if (_particlesSeeded)
        {
            if (sizeChanged && oldW > 4.0 && oldH > 4.0)
                RemapParticlesForResize(oldW, oldH, insetBounds.Width, insetBounds.Height);
        }
        else if (_tier != ModelTierKind.None)
        {
            SeedParticles();
        }

        InvalidateVisual();
    }

    /// <summary>Updates Orb bubble width (32px circular orb up to widened alert micro-capsule) without layout or re-seeding.</summary>
    public void SetOrbBubbleWidth(double bubbleWidth)
    {
        var clamped = double.IsFinite(bubbleWidth) ? Math.Clamp(bubbleWidth, 32.0, 260.0) : 32.0;
        if (Math.Abs(_orbBubbleWidth - clamped) < 0.05 && _cachedClip is not null)
            return;

        _orbBubbleWidth = clamped;
        _localBounds = new Rect(1.0, 1.0, Math.Max(2.0, clamped - 2.0), 30.0);
        _clipRadius = 15.0;
        _cachedClip = null;

        // Orb particles store normalized OrbitRadiusFrac, so width changes NEVER re-seed particles.
        if (!_particlesSeeded && _tier != ModelTierKind.None)
            SeedParticles();

        InvalidateVisual();
    }

    /// <summary>
    /// Updates right-side AI startup banner live stadium width (32px..260px) while keeping the particle field
    /// anchored to <paramref name="layoutBubbleWidth"/> so spring pop-out and shrink-to-orb never stretch or re-seed particles.
    /// </summary>
    public void SetBannerBubbleWidth(double liveBubbleWidth, double layoutBubbleWidth = 0.0)
    {
        var liveClamped = double.IsFinite(liveBubbleWidth) ? Math.Clamp(liveBubbleWidth, 32.0, 260.0) : 32.0;
        var layoutClamped = double.IsFinite(layoutBubbleWidth) && layoutBubbleWidth > 32.0
            ? Math.Clamp(layoutBubbleWidth, 32.0, 260.0)
            : liveClamped;
        var nextLocalW = Math.Max(2.0, liveClamped - 2.0);
        var nextFieldW = Math.Max(nextLocalW, Math.Max(30.0, layoutClamped - 2.0));

        var localChanged = Math.Abs(_localBounds.Width - nextLocalW) > 0.05
            || Math.Abs(_localBounds.Height - 30.0) > 0.05
            || _cachedClip is null;
        var fieldChanged = Math.Abs(_bannerFieldWidth - nextFieldW) > 0.5;
        if (!localChanged && !fieldChanged)
            return;

        var oldFieldW = _bannerFieldWidth;
        _localBounds = new Rect(1.0, 1.0, nextLocalW, 30.0);
        _clipRadius = 15.0;
        _bannerFieldWidth = nextFieldW;
        if (localChanged)
            _cachedClip = null;

        if (_particlesSeeded)
        {
            if (fieldChanged && oldFieldW > 4.0)
                RemapParticlesForResize(oldFieldW, 30.0, nextFieldW, 30.0);
        }
        else if (_tier != ModelTierKind.None)
        {
            SeedParticles();
        }

        InvalidateVisual();
    }

    private void RemapParticlesForResize(double oldW, double oldH, double newW, double newH)
    {
        if (_role == ModelTierFxRole.Orb || _particleCount <= 0) return;
        var sx = newW / oldW;
        var sy = newH / oldH;
        if (!double.IsFinite(sx) || !double.IsFinite(sy) || sx <= 0.0 || sy <= 0.0)
            return;

        for (var i = 0; i < _particleCount; i++)
        {
            ref var p = ref _particles[i];
            if (p.X >= 0.0 && p.X <= oldW)
                p.X *= sx;
            else if (p.X > oldW)
                p.X = newW + (p.X - oldW);

            p.Y *= sy;
            p.AnchorY *= sy;
            p.WaveAmp *= sy;
        }
    }

    /// <summary>Advances randomized particle drift, spin, and organic lifecycle respawns at 120fps.</summary>
    public void Step(double dtSeconds)
    {
        if (_tier == ModelTierKind.None || IsStaticRenderNow())
            return;

        if (!double.IsFinite(dtSeconds) || dtSeconds <= 0.0)
        {
            InvalidateVisual();
            return;
        }

        if (!_particlesSeeded || _seededTier != _tier)
            SeedParticles();

        var step = Math.Clamp(dtSeconds, 0.0, 0.05);
        var w = _role == ModelTierFxRole.Banner
            ? Math.Max(_bannerFieldWidth, _localBounds.Width)
            : _localBounds.Width;
        var h = _localBounds.Height;
        if (w < 8.0 || h < 8.0) return;

        for (var i = 0; i < _particleCount; i++)
        {
            ref var p = ref _particles[i];
            p.Life += step;
            if (p.Life >= p.MaxLife)
            {
                RespawnParticle(ref p, edgeWrap: false, w, h);
                p.Life = 0.0;
            }

            if (_role == ModelTierFxRole.Orb)
                continue;

            if (_tier == ModelTierKind.GptPersist)
            {
                p.X += p.Vx * step;
                if (p.X > w + 14.0 || p.X < -14.0)
                    RespawnParticle(ref p, edgeWrap: true, w, h);
            }
            else
            {
                p.X += p.Vx * step;
                p.Y += p.Vy * step;
                p.Angle += p.Spin * step;

                if (p.X > w + 14.0 || p.X < -14.0)
                    RespawnParticle(ref p, edgeWrap: true, w, h);

                if (p.RailBand > 0)
                {
                    var minY = h * 0.06;
                    var maxY = h * 0.28;
                    if (p.Y < minY) { p.Y = minY; p.Vy = Math.Abs(p.Vy); }
                    if (p.Y > maxY) { p.Y = maxY; p.Vy = -Math.Abs(p.Vy); }
                }
                else if (p.RailBand < 0)
                {
                    var minY = h * 0.72;
                    var maxY = h * 0.94;
                    if (p.Y < minY) { p.Y = minY; p.Vy = Math.Abs(p.Vy); }
                    if (p.Y > maxY) { p.Y = maxY; p.Vy = -Math.Abs(p.Vy); }
                }
                else
                {
                    // Soft Y-reflection on central band (never teleport top <-> bottom!)
                    var minY = h * 0.26;
                    var maxY = h * 0.74;
                    if (p.Y < minY) { p.Y = minY; p.Vy = Math.Abs(p.Vy); }
                    if (p.Y > maxY) { p.Y = maxY; p.Vy = -Math.Abs(p.Vy); }
                }
            }
        }

        InvalidateVisual();
    }

    internal readonly record struct ParticleSnapshotForTest(
        byte Style,
        byte ColorIdx,
        double X,
        double Y,
        double AnchorY,
        double OrbitRadiusFrac,
        double Life,
        double MaxLife,
        int RailBand);

    internal ParticleSnapshotForTest[] CaptureParticleSnapshotForTest()
    {
        var count = _tier == ModelTierKind.None ? 0 : _particleCount;
        var arr = new ParticleSnapshotForTest[count];
        for (var i = 0; i < count; i++)
        {
            ref readonly var p = ref _particles[i];
            arr[i] = new ParticleSnapshotForTest(p.Style, p.ColorIdx, p.X, p.Y, p.AnchorY, p.OrbitRadiusFrac, p.Life, p.MaxLife, p.RailBand);
        }
        return arr;
    }

    internal static double ComputeLifeEnvelopeForTest(double frac) => ComputeLifeEnvelope(frac);
    internal static double ComputeSweepBoostFactorForTest(double phase, double xNorm) => ComputeSweepBoostFactor(phase, xNorm);
    internal static (double UpperX, double UpperRx, double LowerX, double LowerRx) ComputePersistSweepGeometryForTest(double w, double phase) =>
        ComputePersistSweepGeometry(w, phase, isStatic: false);

    internal int[] GetParticleStyleHistogramForTest()
    {
        var counts = new int[4];
        for (var i = 0; i < _particleCount; i++)
        {
            var s = _particles[i].Style;
            if (s < 4) counts[s]++;
        }
        return counts;
    }

    internal void ForceRespawnAllForTest()
    {
        if (_tier == ModelTierKind.None) return;
        var w = Math.Max(30.0, _localBounds.Width);
        var h = Math.Max(20.0, _localBounds.Height);
        for (var i = 0; i < _particleCount; i++)
            RespawnParticle(ref _particles[i], edgeWrap: false, w, h);
        InvalidateVisual();
    }

    private bool IsStaticRenderNow() => _staticOnly || MotionPreferences.IsReducedMotion;

    private void OnSelfSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_role != ModelTierFxRole.Row) return;
        var w = e.NewSize.Width;
        var h = e.NewSize.Height;
        if (w < 4.0 || h < 4.0) return;

        var oldW = _localBounds.Width;
        var oldH = _localBounds.Height;
        var nextBounds = new Rect(0.0, 0.5, w, Math.Max(2.0, h - 1.0));
        var sizeChanged = Math.Abs(oldW - nextBounds.Width) > 0.05
            || Math.Abs(oldH - nextBounds.Height) > 0.05;

        _localBounds = nextBounds;
        _clipRadius = 6.0;
        _cachedClip = null;

        if (_particlesSeeded)
        {
            if (sizeChanged && oldW > 4.0 && oldH > 4.0)
                RemapParticlesForResize(oldW, oldH, nextBounds.Width, nextBounds.Height);
        }
        else if (_tier != ModelTierKind.None)
        {
            SeedParticles();
        }

        InvalidateVisual();
    }

    private void EnsureClipGeometry()
    {
        if (_cachedClip is not null
            && Math.Abs(_cachedClipBounds.X - _localBounds.X) < 0.05
            && Math.Abs(_cachedClipBounds.Y - _localBounds.Y) < 0.05
            && Math.Abs(_cachedClipBounds.Width - _localBounds.Width) < 0.05
            && Math.Abs(_cachedClipBounds.Height - _localBounds.Height) < 0.05
            && Math.Abs(_cachedClipRadius - _clipRadius) < 0.05)
        {
            return;
        }

        _cachedClipBounds = _localBounds;
        _cachedClipRadius = _clipRadius;

        if (_localBounds.Width <= 0.5 || _localBounds.Height <= 0.5)
        {
            _cachedClip = Geometry.Empty;
            return;
        }

        if (_role == ModelTierFxRole.Pill)
        {
            _cachedClip = Squircle.Build(_localBounds, _clipRadius);
        }
        else
        {
            var r = Math.Min(_clipRadius, Math.Min(_localBounds.Width, _localBounds.Height) * 0.5);
            var geo = new RectangleGeometry(_localBounds, r, r);
            geo.Freeze();
            _cachedClip = geo;
        }
    }

    private void SeedParticles()
    {
        if (_tier == ModelTierKind.None)
            return;

        _seedCount++;
        var w = _role == ModelTierFxRole.Banner
            ? Math.Max(_bannerFieldWidth, _localBounds.Width > 8.0 ? _localBounds.Width : 160.0)
            : (_localBounds.Width > 8.0 ? _localBounds.Width : (_role == ModelTierFxRole.Orb ? 30.0 : 220.0));
        var h = _localBounds.Height > 8.0
            ? _localBounds.Height
            : (_role is ModelTierFxRole.Orb or ModelTierFxRole.Banner ? 30.0 : (_role == ModelTierFxRole.Row ? 24.0 : 38.0));

        var count = _role switch
        {
            ModelTierFxRole.Orb => 6,
            ModelTierFxRole.Row => 9,
            ModelTierFxRole.Banner => 11,
            _ => 16,
        };
        _particleCount = Math.Min(count, MaxParticles);

        var isStatic = IsStaticRenderNow();
        var detState = (uint)((_seedSalt * 16777619) ^ ((int)_tier * 397) ^ ((int)_role * 31) ^ 0x517CC1B7);

        double NextRng()
        {
            if (!isStatic) return Random.Shared.NextDouble();
            detState += 0x6D2B79F5u;
            var t = detState;
            t = (t ^ (t >> 15)) * (t | 1u);
            t ^= t + ((t ^ (t >> 7)) * (t | 61u));
            return ((t ^ (t >> 14)) / 4294967296.0);
        }

        // Fisher-Yates shuffle [0,1,2,3] so every emitter guarantees all 4 bespoke style variants immediately
        Span<byte> guaranteed = [0, 1, 2, 3];
        for (var s = 3; s > 0; s--)
        {
            var j = (int)(NextRng() * (s + 1));
            if (j > s) j = s;
            (guaranteed[s], guaranteed[j]) = (guaranteed[j], guaranteed[s]);
        }

        var roleScale = RoleScale();
        for (var i = 0; i < _particleCount; i++)
        {
            var lane = (i % 2 == 0) ? 1 : -1;
            var xFrac = (i + 0.14 + (NextRng() * 0.72)) / _particleCount;
            var x = _role == ModelTierFxRole.Orb ? w * 0.5 : (0.04 + (xFrac * 0.92)) * w;

            double y;
            var railBand = lane;
            if (_role == ModelTierFxRole.Orb)
            {
                y = h * 0.5;
            }
            else if (NextRng() < 0.85)
            {
                y = lane > 0
                    ? (0.08 + (NextRng() * 0.18)) * h
                    : (0.74 + (NextRng() * 0.18)) * h;
            }
            else
            {
                railBand = 0;
                y = (0.34 + (NextRng() * 0.32)) * h;
            }

            ref var p = ref _particles[i];
            p.X = x;
            p.Y = y;
            p.AnchorY = y;
            p.RailBand = railBand;
            p.Lane = lane;
            p.OrbitBaseAngle = ((i / (double)_particleCount) * Math.Tau) + (NextRng() * 0.45);
            p.OrbitRadiusFrac = 0.28 + (NextRng() * 0.11);
            p.OrbitTurns = lane;

            var forcedStyle = i < 4 ? (int)guaranteed[i] : -1;
            ConfigureParticleStyle(ref p, NextRng, roleScale, w, h, forcedStyle);
            // Evenly stagger initial lifecycles so particles expire and organically respawn one-by-one at a steady uniform cadence
            p.Life = Math.Clamp(((i + 0.15 + (NextRng() * 0.70)) / _particleCount) * p.MaxLife, 0.0, p.MaxLife * 0.98);
            if (_tier == ModelTierKind.GptPersist)
                p.Y = p.AnchorY;
        }

        _seededTier = _tier;
        _particlesSeeded = true;
    }

    private void RespawnParticle(ref FxParticle p, bool edgeWrap, double w, double h)
    {
        static double LiveRng() => Random.Shared.NextDouble();

        var roleScale = RoleScale();
        var lane = LiveRng() < 0.5 ? 1 : -1;
        p.Lane = lane;

        if (_role == ModelTierFxRole.Orb)
        {
            p.OrbitBaseAngle = LiveRng() * Math.Tau;
            p.OrbitRadiusFrac = 0.28 + (LiveRng() * 0.11);
            p.OrbitTurns = lane;
        }
        else
        {
            if (LiveRng() < 0.85)
            {
                p.RailBand = lane;
                p.Y = lane > 0
                    ? (0.08 + (LiveRng() * 0.18)) * h
                    : (0.74 + (LiveRng() * 0.18)) * h;
            }
            else
            {
                p.RailBand = 0;
                p.Y = (0.34 + (LiveRng() * 0.32)) * h;
            }
            p.AnchorY = p.Y;
        }

        ConfigureParticleStyle(ref p, LiveRng, roleScale, w, h, forcedStyle: -1);

        if (_role != ModelTierFxRole.Orb)
        {
            if (edgeWrap)
            {
                // Re-enter cleanly from off-screen (where edgeFade == 0.0) in mid-visible lifecycle
                // so density remains smooth without popping into view or double-fading.
                p.X = p.Vx >= 0.0 ? -12.0 : w + 12.0;
                p.Life = p.MaxLife * (0.24 + (LiveRng() * 0.18));
            }
            else
            {
                p.X = (0.05 + (LiveRng() * 0.90)) * w;
            }
        }

        if (_tier == ModelTierKind.GptPersist)
            p.Y = p.AnchorY;
    }

    private void ConfigureParticleStyle(
        ref FxParticle p,
        Func<double> rng,
        double roleScale,
        double w,
        double h,
        int forcedStyle)
    {
        p.Style = forcedStyle >= 0 ? (byte)forcedStyle : PickWeightedStyle(_tier, rng());
        p.ColorIdx = (byte)Math.Min(4, (int)(rng() * 5));
        p.AltColorIdx = (byte)Math.Min(4, (int)(rng() * 5));
        p.Phase = rng() * Math.Tau;
        p.TwinkleHarmonic = rng() > 0.45 ? 2 : 1;
        p.AlphaBase = 0.56 + (rng() * 0.40);
        p.Angle = (rng() - 0.5) * Math.PI;
        p.Spin = (rng() - 0.5) * 0.85;
        p.WaveAmp = h * (0.075 + (rng() * 0.075));
        p.WaveFreq = 0.022 + (rng() * 0.018);
        p.StreakLen = (5.5 + (rng() * 9.0)) * roleScale;
        p.PairDist = (2.2 + (rng() * 2.8)) * roleScale;
        p.MaxLife = 4.8 + (rng() * 4.8);

        switch (_tier)
        {
            case ModelTierKind.GeminiXHigh:
                p.Vx = (rng() - 0.5) * 3.6;
                p.Vy = (rng() - 0.5) * 0.95;
                p.Size = p.Style switch
                {
                    0 => (1.55 + (rng() * 1.95)) * roleScale,
                    1 => (1.45 + (rng() * 1.65)) * roleScale,
                    2 => (1.35 + (rng() * 1.50)) * roleScale,
                    _ => (1.20 + (rng() * 1.40)) * roleScale,
                };
                break;

            case ModelTierKind.GptPersist:
                p.Vx = (10.5 + (rng() * 10.5)) * p.Lane;
                p.Vy = 0.0;
                p.AnchorY = p.Lane > 0
                    ? h * (0.16 + (rng() * 0.11))
                    : h * (0.73 + (rng() * 0.11));
                p.Size = p.Style switch
                {
                    0 => (1.10 + (rng() * 1.35)) * roleScale,
                    1 => (1.45 + (rng() * 1.55)) * roleScale,
                    2 => (1.15 + (rng() * 1.35)) * roleScale,
                    _ => (1.05 + (rng() * 1.15)) * roleScale,
                };
                break;

            case ModelTierKind.GptUltra:
                p.Vx = 4.2 + (rng() * 9.0);
                p.Vy = (rng() - 0.5) * 1.1;
                p.Size = p.Style switch
                {
                    0 => (0.95 + (rng() * 1.30)) * roleScale,
                    1 => (1.85 + (rng() * 2.05)) * roleScale,
                    2 => (1.05 + (rng() * 1.25)) * roleScale,
                    _ => (1.30 + (rng() * 1.50)) * roleScale,
                };
                break;

            case ModelTierKind.GptMax:
                p.Vx = 20.0 + (rng() * 24.0);
                p.Vy = (rng() - 0.5) * 1.4;
                p.Angle = -0.14 + ((rng() - 0.5) * 0.22);
                p.Size = p.Style switch
                {
                    0 => (1.05 + (rng() * 1.35)) * roleScale,
                    1 => (1.30 + (rng() * 1.45)) * roleScale,
                    2 => (1.10 + (rng() * 1.30)) * roleScale,
                    _ => (1.20 + (rng() * 1.55)) * roleScale,
                };
                break;
        }
    }

    private static byte PickWeightedStyle(ModelTierKind tier, double r)
    {
        var cdf = StyleCdfFor(tier);
        for (byte i = 0; i < 4; i++)
        {
            if (r <= cdf[i]) return i;
        }
        return 3;
    }

    private double RoleScale() => _role switch
    {
        ModelTierFxRole.Orb => OrbParticleScale,
        ModelTierFxRole.Row => RowParticleScale,
        ModelTierFxRole.Banner => BannerParticleScale,
        _ => PillParticleScale,
    };

    private double RoleMasterAlpha() => _role switch
    {
        ModelTierFxRole.Orb => 0.92,
        ModelTierFxRole.Row => 0.86,
        ModelTierFxRole.Banner => 0.94,
        _ => 0.96,
    };

    protected override void OnRender(DrawingContext dc)
    {
        if (_tier == ModelTierKind.None || _intensityScale <= 0.005)
            return;

        if (_role == ModelTierFxRole.Row && (_localBounds.Width < 4.0 || _localBounds.Height < 4.0))
        {
            if (ActualWidth >= 4.0 && ActualHeight >= 4.0)
                _localBounds = new Rect(0.0, 0.5, ActualWidth, Math.Max(2.0, ActualHeight - 1.0));
            else
                return;
        }

        var w = _localBounds.Width;
        var h = _localBounds.Height;
        if (w < 6.0 || h < 6.0) return;

        var pal = ModelTierPalette.Get(_tier, _lightSurface);
        if (pal is null) return;

        if (!_particlesSeeded || _seededTier != _tier)
            SeedParticles();

        EnsureClipGeometry();
        if (_cachedClip is null || _cachedClip == Geometry.Empty) return;

        var isStatic = IsStaticRenderNow();
        var phase = ModelTierFxClock.EffectivePhase(isStatic);
        var cycleRad = phase * Math.Tau;

        // Strictly clip ALL washes, sweeps, and particles inside the 1px-inset inner contour (ZERO edge glow!)
        dc.PushClip(_cachedClip);
        _originShift.X = _localBounds.X;
        _originShift.Y = _localBounds.Y;
        dc.PushTransform(_originShift);

        var localRect = new Rect(0, 0, w, h);

        // 1. Interior Optical Wash (serene breathing on Pill/Orb; subtle ambient shimmer on Row)
        RenderWash(dc, pal, localRect, phase, cycleRad, isStatic);

        // 2. Master-Clock Synchronized Light Sweep (popover Rows only — never on outer Pill/Orb!)
        if (ShouldRenderSweepForRole(_role))
            RenderSweep(dc, pal, w, h, phase, isStatic);

        // 3. Randomized 4-Variant Typography-Safe Micro-Particles
        RenderParticles(dc, pal, w, h, phase, cycleRad, isStatic);

        dc.Pop(); // _originShift
        dc.Pop(); // _cachedClip
    }

    private void RenderWash(
        DrawingContext dc,
        ModelTierPalette pal,
        Rect rect,
        double phase,
        double cycleRad,
        bool isStatic)
    {
        var breathe = _role == ModelTierFxRole.Row
            ? (isStatic ? 0.90 : 0.82 + (0.18 * (0.5 - (0.5 * Math.Cos(cycleRad)))))
            : (isStatic ? 0.90 : 0.88 + (0.12 * (0.5 - (0.5 * Math.Cos(cycleRad)))));
        var washOp = Math.Clamp(breathe * 0.92 * _intensityScale, 0.0, 1.0);
        if (washOp <= 0.005) return;

        dc.PushOpacity(washOp);

        if (_role == ModelTierFxRole.Orb)
        {
            // Calm serene ambient orb wash (zero fast horizontal panning)
            dc.DrawRectangle(pal.OrbWashPrimary, null, rect);
            if (pal.OrbWashSecondary is not null)
                dc.DrawRectangle(pal.OrbWashSecondary, null, rect);
        }
        else if (_role == ModelTierFxRole.Row)
        {
            dc.DrawRectangle(pal.RowWashPrimary, null, rect);
            if (pal.RowWashSecondary is not null)
            {
                var panX = isStatic ? 0.0 : Math.Sin(cycleRad) * (rect.Width * 0.08);
                _washPanTransform.X = panX;
                _washPanTransform.Y = 0.0;
                dc.PushTransform(_washPanTransform);
                dc.PushOpacity(0.70);
                dc.DrawRectangle(pal.RowWashSecondary, null, new Rect(-rect.Width * 0.12, 0, rect.Width * 1.24, rect.Height));
                dc.Pop();
                dc.Pop();
            }
        }
        else
        {
            // Calm serene ambient pill wash (gentle breathing only, zero fast horizontal panning)
            dc.DrawRectangle(pal.PillWashPrimary, null, rect);
            if (pal.PillWashSecondary is not null)
                dc.DrawRectangle(pal.PillWashSecondary, null, rect);
            if (pal.PillWashTertiary is not null)
                dc.DrawRectangle(pal.PillWashTertiary, null, rect);
        }

        dc.Pop();
    }

    private void RenderSweep(
        DrawingContext dc,
        ModelTierPalette pal,
        double w,
        double h,
        double phase,
        bool isStatic)
    {
        _sweepRenderCount++;
        var baseSweepOp = (_role == ModelTierFxRole.Row ? 0.86 : 0.92) * _intensityScale;
        if (baseSweepOp <= 0.005) return;

        if (_tier == ModelTierKind.GptPersist)
        {
            // Dual counter-flowing seamless ∞ wave ribbons locked 1:1 to master phase.
            // Travel margin (0.7 * waveW > max radius 0.58 * waveW) guarantees both ellipses exit
            // 100% outside the clip before wrapping (zero 4.4s wrap flash!).
            var (upperX, upperRx, lowerX, lowerRx) = ComputePersistSweepGeometry(w, phase, isStatic);
            var waveRy = h * 0.72 * 0.52;

            var upperOp = (isStatic ? 0.62 : 0.86) * baseSweepOp;
            dc.PushOpacity(Math.Clamp(upperOp, 0.0, 1.0));
            dc.DrawEllipse(pal.SweepPrimary, null, new Point(upperX, h * 0.28), upperRx, waveRy);
            dc.Pop();

            if (pal.SweepSecondary is not null)
            {
                var lowerOp = (isStatic ? 0.54 : 0.78) * baseSweepOp;
                dc.PushOpacity(Math.Clamp(lowerOp, 0.0, 1.0));
                dc.DrawEllipse(pal.SweepSecondary, null, new Point(lowerX, h * 0.74), lowerRx, waveRy);
                dc.Pop();
            }
            return;
        }

        // Synchronized single/double skewed prism/sheen/plasma beam sweeping over phase [0.06..0.78]
        double beamWidthFrac;
        double skewDeg;
        if (_tier == ModelTierKind.GeminiXHigh)
        {
            beamWidthFrac = _role == ModelTierFxRole.Orb ? 0.56 : (_role == ModelTierFxRole.Row ? 0.28 : 0.34);
            skewDeg = -26.0;
        }
        else if (_tier == ModelTierKind.GptUltra)
        {
            beamWidthFrac = _role == ModelTierFxRole.Orb ? 0.68 : 0.54;
            skewDeg = -10.0;
        }
        else
        {
            // GptMax molten plasma beam
            beamWidthFrac = _role == ModelTierFxRole.Orb ? 0.58 : 0.36;
            skewDeg = -16.0;
        }

        var beamW = Math.Max(14.0, w * beamWidthFrac);
        double sweepEnv;
        double sweepPos;
        if (isStatic)
        {
            sweepPos = 0.56;
            sweepEnv = 0.44;
        }
        else
        {
            if (phase < 0.04 || phase > 0.80)
            {
                sweepEnv = 0.0;
                sweepPos = 1.5;
            }
            else
            {
                var t = Math.Clamp((phase - 0.04) / 0.74, 0.0, 1.0);
                // Smooth acceleration + silky glide with C1 fade-in/out envelope
                sweepPos = -0.35 + (1.70 * EaseInOutCubic(t));
                sweepEnv = Smoothstep(0.0, 0.16, t) * Smoothstep(0.0, 0.22, 1.0 - t);
            }
        }

        var primaryOp = Math.Clamp(sweepEnv * baseSweepOp, 0.0, 1.0);
        if (primaryOp > 0.005)
        {
            var cx = sweepPos * w;
            var skewTan = Math.Tan(skewDeg * (Math.PI / 180.0));
            _sweepPrimaryTransform.Matrix = new Matrix(1.0, 0.0, skewTan, 1.0, cx - (beamW * 0.5) - (skewTan * h * 0.5), 0.0);
            dc.PushTransform(_sweepPrimaryTransform);
            dc.PushOpacity(primaryOp);
            dc.DrawRectangle(pal.SweepPrimary, null, new Rect(0, -h * 0.16, beamW, h * 1.32));
            dc.Pop();
            dc.Pop();
        }

        // Gemini XHigh counter-prism glint beam (sweeping right-to-left across 0.18..0.74)
        if (_tier == ModelTierKind.GeminiXHigh && pal.SweepSecondary is not null && _role != ModelTierFxRole.Orb)
        {
            double counterOp;
            double counterPos;
            if (isStatic)
            {
                counterPos = 0.24;
                counterOp = 0.30 * baseSweepOp;
            }
            else if (phase >= 0.18 && phase <= 0.74)
            {
                var ct = (phase - 0.18) / 0.56;
                counterPos = 1.25 - (1.50 * ct);
                counterOp = Math.Sin(ct * Math.PI) * 0.62 * baseSweepOp;
            }
            else
            {
                counterOp = 0.0;
                counterPos = -1.0;
            }

            if (counterOp > 0.005)
            {
                var cw = Math.Max(10.0, w * 0.20);
                var skewTan = Math.Tan(22.0 * (Math.PI / 180.0));
                _sweepSecondaryTransform.Matrix = new Matrix(1.0, 0.0, skewTan, 1.0, (counterPos * w) - (cw * 0.5) - (skewTan * h * 0.5), 0.0);
                dc.PushTransform(_sweepSecondaryTransform);
                dc.PushOpacity(Math.Clamp(counterOp, 0.0, 1.0));
                dc.DrawRectangle(pal.SweepSecondary, null, new Rect(0, -h * 0.16, cw, h * 1.32));
                dc.Pop();
                dc.Pop();
            }
        }
    }

    private void RenderParticles(
        DrawingContext dc,
        ModelTierPalette pal,
        double w,
        double h,
        double phase,
        double cycleRad,
        bool isStatic)
    {
        var masterAlpha = RoleMasterAlpha() * (isStatic ? 0.86 : 1.0) * _intensityScale;
        if (masterAlpha <= 0.01) return;

        var orbMinDim = Math.Min(w, h);
        var bannerFieldW = _role == ModelTierFxRole.Banner ? Math.Max(_bannerFieldWidth, w) : w;
        var bannerOffsetX = _role == ModelTierFxRole.Banner ? (w - bannerFieldW) * 0.5 : 0.0;

        for (var i = 0; i < _particleCount; i++)
        {
            ref readonly var p = ref _particles[i];
            double drawX;
            double drawY;

            if (_role == ModelTierFxRole.Orb)
            {
                var orbitAngle = p.OrbitBaseAngle + (cycleRad * p.OrbitTurns);
                var orbitRadius = orbMinDim * p.OrbitRadiusFrac;
                var cx = _orbBubbleWidth > 34.0 ? 15.0 : w * 0.5;
                drawX = cx + (Math.Cos(orbitAngle) * orbitRadius);
                drawY = (h * 0.5) + (Math.Sin(orbitAngle) * orbitRadius);
            }
            else if (_tier == ModelTierKind.GptPersist)
            {
                var wavePhase = (p.X * p.WaveFreq) + (isStatic ? 0.0 : cycleRad * p.Lane) + p.Phase;
                drawX = p.X + bannerOffsetX;
                drawY = p.AnchorY + (Math.Sin(wavePhase) * p.WaveAmp * p.Lane);
            }
            else
            {
                drawX = p.X + bannerOffsetX;
                drawY = p.Y;
            }

            if (_role == ModelTierFxRole.Banner && (drawX < -16.0 || drawX > w + 16.0))
                continue;

            var lifeEnv = 1.0;
            if (!isStatic && p.MaxLife > 0.01)
                lifeEnv = ComputeLifeEnvelope(p.Life / p.MaxLife);

            var harmonicWave = isStatic
                ? 0.66 + (0.34 * Math.Sin(p.Phase))
                : 0.28 + (0.72 * Math.Pow(0.5 + (0.5 * Math.Sin((cycleRad * p.TwinkleHarmonic) + p.Phase)), 1.5));

            var sweepBoost = (!isStatic && ShouldRenderSweepForRole(_role) && w > 0.0)
                ? ComputeSweepBoostFactor(phase, drawX / w)
                : 1.0;

            var edgeFade = 1.0;
            if (_role != ModelTierFxRole.Orb)
            {
                var edgePad = Math.Min(18.0, w * 0.07);
                if (drawX < edgePad) edgeFade = Smoothstep(0.0, edgePad, drawX);
                else if (drawX > w - edgePad) edgeFade = Smoothstep(0.0, edgePad, w - drawX);
            }

            var textSafe = ComputeTextSafeFactor(_role, drawX, drawY, w, h);
            var alpha = Math.Min(1.0, p.AlphaBase * harmonicWave * sweepBoost * masterAlpha * edgeFade * textSafe * lifeEnv);
            if (alpha <= 0.025) continue;

            dc.PushOpacity(alpha);
            switch (_tier)
            {
                case ModelTierKind.GeminiXHigh:
                    DrawGeminiParticle(dc, pal, _particleTransforms[i], drawX, drawY, in p, harmonicWave);
                    break;
                case ModelTierKind.GptPersist:
                    DrawPersistParticle(dc, pal, _particleTransforms[i], drawX, drawY, in p, harmonicWave);
                    break;
                case ModelTierKind.GptUltra:
                    DrawUltraParticle(dc, pal, _particleTransforms[i], drawX, drawY, in p, harmonicWave);
                    break;
                case ModelTierKind.GptMax:
                    DrawMaxParticle(dc, pal, _particleTransforms[i], drawX, drawY, in p, harmonicWave);
                    break;
            }
            dc.Pop();
        }
    }

    // 1. GEMINI XHIGH — 4 Randomized Crystalline Prism & Starlight Styles
    private void DrawGeminiParticle(
        DrawingContext dc,
        ModelTierPalette pal,
        MatrixTransform slotTransform,
        double x,
        double y,
        in FxParticle p,
        double glint)
    {
        var r = p.Size * (0.80 + (glint * 0.42));
        var fill = pal.ParticleBrushes[p.ColorIdx];

        switch (p.Style)
        {
            case 0:
            {
                // Style 0: Sharp 4-point concave Gemini star (✦) + crisp white core
                slotTransform.Matrix = BuildScaleRotateTranslate(r * 1.48, r * 1.48, 0.0, x, y);
                dc.PushTransform(slotTransform);
                dc.DrawGeometry(fill, null, UnitGeminiStar);
                dc.Pop();
                dc.DrawEllipse(pal.CoreWhiteBrush, null, new Point(x, y), Math.Max(0.55, r * 0.24), Math.Max(0.55, r * 0.24));
                break;
            }
            case 1:
            {
                // Style 1: Elongated faceted crystal diamond shard (◇) with specular edge
                slotTransform.Matrix = BuildScaleRotateTranslate(r, r, p.Angle * 0.45, x, y);
                dc.PushTransform(slotTransform);
                dc.DrawGeometry(fill, pal.SpecularEdgePen, UnitCrystalDiamond);
                dc.Pop();
                break;
            }
            case 2:
            {
                // Style 2: Slender angled crystalline prism needle
                var len = r * (_role == ModelTierFxRole.Orb ? 1.55 : 2.35);
                var thickness = Math.Max(0.90, r * 0.44);
                slotTransform.Matrix = BuildScaleRotateTranslate(1.0, 1.0, p.Angle - 0.32, x, y);
                dc.PushTransform(slotTransform);
                dc.DrawRoundedRectangle(pal.PrismNeedleBrush, null, new Rect(-len, -thickness * 0.5, len * 2.0, thickness), thickness * 0.5, thickness * 0.5);
                dc.Pop();
                break;
            }
            default:
            {
                // Style 3: Angled micro-facet glint with asymmetric cross flare
                var ang = p.Angle * 0.7;
                var c = Math.Cos(ang);
                var s = Math.Sin(ang);
                var hx = r * 1.15;
                var hy = r * 0.78;
                var pen = pal.ParticleThinPens[p.ColorIdx];
                dc.DrawLine(pen, new Point(x - (hx * c), y - (hx * s)), new Point(x + (hx * c), y + (hx * s)));
                dc.DrawLine(pen, new Point(x + (hy * s), y - (hy * c)), new Point(x - (hy * s), y + (hy * c)));
                dc.DrawEllipse(pal.CoreWhiteBrush, null, new Point(x, y), Math.Max(0.65, r * 0.34), Math.Max(0.65, r * 0.34));
                break;
            }
        }
    }

    // 2. GPT PERSIST (持续模式) — 4 Randomized Bioluminescent ∞ Flow Styles
    private void DrawPersistParticle(
        DrawingContext dc,
        ModelTierPalette pal,
        MatrixTransform slotTransform,
        double x,
        double y,
        in FxParticle p,
        double glint)
    {
        var r = p.Size * (0.85 + (glint * 0.30));

        switch (p.Style)
        {
            case 0:
            {
                // Style 0: Bioluminescent pearl with laminar trailing wake
                if (_role != ModelTierFxRole.Orb)
                {
                    var tailLen = r * 4.8;
                    var th = Math.Max(0.9, r * 0.68);
                    var dirScale = p.Lane >= 0 ? 1.0 : -1.0;
                    slotTransform.Matrix = BuildScaleRotateTranslate(dirScale, 1.0, 0.0, x, y);
                    dc.PushTransform(slotTransform);
                    dc.DrawRoundedRectangle(pal.PersistWakeBrush, null, new Rect(-tailLen, -th * 0.5, tailLen, th), th * 0.5, th * 0.5);
                    dc.Pop();
                }
                dc.DrawEllipse(pal.ParticleHaloBrushes[p.ColorIdx], null, new Point(x, y), r * 2.30, r * 2.30);
                break;
            }
            case 1:
            {
                // Style 1: Slender curved crescent / ∞ current wisp
                var span = r * (_role == ModelTierFxRole.Orb ? 1.55 : 2.15);
                var bend = r * 0.78 * p.Lane;
                slotTransform.Matrix = BuildScaleRotateTranslate(span, bend, 0.0, x, y);
                dc.PushTransform(slotTransform);
                var pen = pal.ParticleThinPens[p.ColorIdx];
                dc.DrawGeometry(null, pen, UnitCrescentArc);
                dc.Pop();
                break;
            }
            case 2:
            {
                // Style 2: Translucent aqua droplet mote with delicate specular ring
                dc.DrawEllipse(pal.ParticleHaloBrushes[p.ColorIdx], null, new Point(x, y), r * 1.65, r * 1.65);
                dc.DrawEllipse(null, pal.SpecularEdgePen, new Point(x, y), r * 1.05, r * 1.05);
                break;
            }
            default:
            {
                // Style 3: Twin-dot paired micro-ripple spark (evoking ∞ dual cadence)
                var dx = Math.Cos(p.Angle * 0.4) * p.PairDist * 0.85;
                var dy = Math.Sin(p.Angle * 0.4) * p.PairDist * 0.45;
                var p1 = new Point(x - dx, y - dy);
                var p2 = new Point(x + dx, y + dy);
                dc.DrawLine(pal.SoftLinkPen, p1, p2);
                dc.DrawEllipse(pal.CoreWhiteBrush, null, p1, Math.Max(0.70, r * 0.65), Math.Max(0.70, r * 0.65));
                dc.DrawEllipse(pal.ParticleBrushes[p.AltColorIdx], null, p2, Math.Max(0.55, r * 0.48), Math.Max(0.55, r * 0.48));
                break;
            }
        }
    }

    // 3. GPT ULTRA — 4 Randomized Cosmic Nebula & Starlight Styles
    private void DrawUltraParticle(
        DrawingContext dc,
        ModelTierPalette pal,
        MatrixTransform slotTransform,
        double x,
        double y,
        in FxParticle p,
        double twinkle)
    {
        switch (p.Style)
        {
            case 0:
            {
                // Style 0: Crisp starlight pinpoint + violet corona (Codex Ultra anchor)
                var r = p.Size * (0.74 + (twinkle * 0.44));
                dc.DrawEllipse(pal.ParticleHaloBrushes[p.ColorIdx], null, new Point(x, y), r * 2.75, r * 2.75);
                dc.DrawEllipse(pal.CoreWhiteBrush, null, new Point(x, y), Math.Max(0.58, r * 0.66), Math.Max(0.58, r * 0.66));
                break;
            }
            case 1:
            {
                // Style 1: Soft radial cosmic bokeh orb
                var rad = p.Size * (1.22 + (twinkle * 0.42));
                dc.DrawEllipse(pal.ParticleHaloBrushes[p.ColorIdx], null, new Point(x, y), rad, rad);
                break;
            }
            case 2:
            {
                // Style 2: Tiny tilted binary star-pair (primary + companion)
                var r = p.Size * (0.78 + (twinkle * 0.34));
                var ox = Math.Cos(p.Angle) * p.PairDist;
                var oy = Math.Sin(p.Angle) * p.PairDist * 0.6;
                dc.DrawEllipse(pal.ParticleHaloBrushes[p.ColorIdx], null, new Point(x, y), r * 2.30, r * 2.30);
                dc.DrawEllipse(pal.ParticleBrushes[p.AltColorIdx], null, new Point(x + ox, y + oy), Math.Max(0.55, r * 0.56), Math.Max(0.55, r * 0.56));
                break;
            }
            default:
            {
                // Style 3: Faint velvety elliptical stardust puff
                var r = p.Size * (1.10 + (twinkle * 0.35));
                slotTransform.Matrix = BuildScaleRotateTranslate(1.45, 0.82, p.Angle * 0.5, x, y);
                dc.PushTransform(slotTransform);
                dc.DrawEllipse(pal.ParticleHaloBrushes[p.ColorIdx], null, new Point(0, 0), r * 1.85, r * 1.85);
                dc.Pop();
                break;
            }
        }
    }

    // 4. GPT MAX — 4 Randomized Molten Champagne-Gold & Rose-Copper Plasma Styles
    private void DrawMaxParticle(
        DrawingContext dc,
        ModelTierPalette pal,
        MatrixTransform slotTransform,
        double x,
        double y,
        in FxParticle p,
        double glint)
    {
        var r = p.Size * (0.84 + (glint * 0.42));

        switch (p.Style)
        {
            case 0:
            {
                // Style 0: Tapered molten champagne-gold plasma streak + hot #FFFBEB tip
                var len = _role == ModelTierFxRole.Orb ? r * 2.4 : p.StreakLen * (0.72 + (glint * 0.46));
                var th = Math.Max(0.88, r * 0.78);
                slotTransform.Matrix = BuildScaleRotateTranslate(1.0, 1.0, p.Angle, x, y);
                dc.PushTransform(slotTransform);
                dc.DrawRoundedRectangle(pal.MaxStreakBrush, null, new Rect(-len, -th * 0.5, len + 1.5, th), th * 0.5, th * 0.5);
                dc.DrawEllipse(pal.CoreWhiteBrush, null, new Point(1.0, 0.0), Math.Max(0.65, r * 0.56), Math.Max(0.65, r * 0.56));
                dc.Pop();
                break;
            }
            case 1:
            {
                // Style 1: Warm angled molten ember diamond fleck + white-gold core
                slotTransform.Matrix = BuildScaleRotateTranslate(r, r, p.Angle + 0.35, x, y);
                dc.PushTransform(slotTransform);
                dc.DrawGeometry(pal.ParticleBrushes[p.ColorIdx], null, UnitEmberDiamond);
                dc.Pop();
                dc.DrawEllipse(pal.CoreWhiteBrush, null, new Point(x, y), Math.Max(0.50, r * 0.35), Math.Max(0.50, r * 0.35));
                break;
            }
            case 2:
            {
                // Style 2: Bright solar spark with radiant amber-white core
                dc.DrawEllipse(pal.MaxSolarHaloBrush, null, new Point(x, y), r * 2.55, r * 2.55);
                dc.DrawEllipse(pal.CoreWhiteBrush, null, new Point(x, y), Math.Max(0.62, r * 0.58), Math.Max(0.62, r * 0.58));
                break;
            }
            default:
            {
                // Style 3: Rose-copper shimmer bokeh mote
                dc.DrawEllipse(pal.MaxRoseHaloBrush, null, new Point(x, y), r * 2.15, r * 2.15);
                break;
            }
        }
    }

    private static double ComputeTextSafeFactor(ModelTierFxRole role, double x, double y, double w, double h)
    {
        if (role == ModelTierFxRole.Orb) return 1.0;

        var xFrac = w > 0.0 ? x / w : 0.5;
        var yFrac = h > 0.0 ? y / h : 0.5;
        var distFromMid = Math.Abs(yFrac - 0.5) * 2.0;
        var verticalFactor = 0.23 + (0.77 * Smoothstep(0.32, 0.58, distFromMid));

        if (role == ModelTierFxRole.Banner)
        {
            var bannerVert = 0.26 + (0.74 * Smoothstep(0.32, 0.58, distFromMid));
            if (x < 22.0) return Math.Min(bannerVert, 0.55);
            if (x > w - 12.0) return Math.Max(bannerVert, 0.80);
            return bannerVert;
        }

        if (role == ModelTierFxRole.Pill)
        {
            if (x < 36.0) return Math.Min(verticalFactor, 0.34);
            if (xFrac > 0.92) return Math.Max(verticalFactor, 0.82);
            return verticalFactor;
        }

        // Row
        var factor = verticalFactor;
        if (x < 16.0)
            factor *= 0.45;
        else if (xFrac > 0.55)
            factor *= 1.0 - (0.42 * Smoothstep(0.55, 0.76, xFrac));
        return factor;
    }

    private static (double UpperX, double UpperRx, double LowerX, double LowerRx) ComputePersistSweepGeometry(
        double w,
        double phase,
        bool isStatic)
    {
        var waveW = Math.Max(w * 0.44, 18.0);
        var travel = w + (waveW * 1.4);
        var upperX = isStatic
            ? w * 0.28
            : ((phase * travel) % travel) - (waveW * 0.7);
        var lowerX = isStatic
            ? w * 0.64
            : (((1.0 - phase) * travel) % travel) - (waveW * 0.7);
        return (upperX, waveW * 0.55, lowerX, waveW * 0.58);
    }

    private static double ComputeLifeEnvelope(double fracRaw)
    {
        var frac = Math.Clamp(fracRaw, 0.0, 1.0);
        return Smoothstep(0.0, 0.24, frac) * Smoothstep(0.0, 0.24, 1.0 - frac);
    }

    private static double ComputeSweepBoostFactor(double phase, double xNorm)
    {
        var sweepEnv = Smoothstep(0.04, 0.14, phase) * Smoothstep(0.0, 0.16, 0.80 - phase);
        if (sweepEnv <= 0.0005) return 1.0;

        var sweepNorm = Math.Clamp((phase - 0.08) / 0.68, -0.2, 1.25);
        var dist = Math.Abs(xNorm - sweepNorm);
        if (dist >= 0.22) return 1.0;

        var spatial = Smoothstep(0.0, 1.0, 1.0 - (dist / 0.22));
        return 1.0 + (0.42 * sweepEnv * spatial);
    }

    internal static double Smoothstep(double edge0, double edge1, double x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - (2.0 * t));
    }

    private static double EaseInOutCubic(double t) =>
        t < 0.5 ? 4.0 * t * t * t : 1.0 - (Math.Pow((-2.0 * t) + 2.0, 3.0) * 0.5);

    private static Matrix BuildScaleRotateTranslate(double sx, double sy, double radians, double tx, double ty)
    {
        if (Math.Abs(radians) < 1e-6)
            return new Matrix(sx, 0.0, 0.0, sy, tx, ty);

        var c = Math.Cos(radians);
        var s = Math.Sin(radians);
        return new Matrix(sx * c, sx * s, -sy * s, sy * c, tx, ty);
    }

    private static StreamGeometry BuildUnitGeminiStar()
    {
        const double inner = 0.21;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, -1.0), isFilled: true, isClosed: true);
            ctx.QuadraticBezierTo(new Point(inner, -inner), new Point(1.0, 0.0), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(inner, inner), new Point(0.0, 1.0), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(-inner, inner), new Point(-1.0, 0.0), isStroked: false, isSmoothJoin: false);
            ctx.QuadraticBezierTo(new Point(-inner, -inner), new Point(0.0, -1.0), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildUnitDiamond(double rx, double ry)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0.0, -ry), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(rx, 0.0), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(0.0, ry), isStroked: true, isSmoothJoin: false);
            ctx.LineTo(new Point(-rx, 0.0), isStroked: true, isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildUnitCrescentArc()
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(-1.0, 0.35), isFilled: false, isClosed: false);
            ctx.QuadraticBezierTo(new Point(0.0, -0.65), new Point(1.0, 0.35), isStroked: true, isSmoothJoin: true);
        }
        geo.Freeze();
        return geo;
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
}

/// <summary>
/// Synchronized master-clock status-dot motif rendered behind the task row's pool dot inside
/// <c>AgyTasksPopover</c>: 4-pt star glint for Gemini XHigh, expanding aqua sonar ring for GPT Persist,
/// velvety cosmic violet aura for GPT Ultra, radiant gold-rose halo for GPT Max.
/// Zero steady-state allocations, zero BlurEffect.
/// </summary>
internal sealed class ModelTierDotFlare : FrameworkElement
{
    public const double CanvasSize = 15.0;
    private const double Center = CanvasSize * 0.5;

    private readonly RotateTransform _starRotate = new(0.0, Center, Center);
    private ModelTierKind _tier = ModelTierKind.None;
    private bool _lightSurface;

    public ModelTierDotFlare()
    {
        Width = CanvasSize;
        Height = CanvasSize;
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    public ModelTierKind Tier => _tier;

    public void Configure(ModelTierKind tier, bool lightSurface)
    {
        if (_tier == tier && _lightSurface == lightSurface) return;
        _tier = tier;
        _lightSurface = lightSurface;
        Visibility = tier == ModelTierKind.None ? Visibility.Collapsed : Visibility.Visible;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_tier == ModelTierKind.None) return;
        var pal = ModelTierPalette.Get(_tier, _lightSurface);
        if (pal is null) return;

        var isStatic = MotionPreferences.IsReducedMotion;
        var phase = ModelTierFxClock.EffectivePhase(isStatic);
        var pulse = isStatic ? 0.65 : 0.5 - (0.5 * Math.Cos(phase * Math.Tau));

        switch (_tier)
        {
            case ModelTierKind.GeminiXHigh:
            {
                // Delicate 4-point star glint rotating smoothly in lockstep with master clock
                var arm = 3.8 + (pulse * 1.3);
                var op = 0.68 + (pulse * 0.32);
                dc.PushOpacity(op * 0.70);
                dc.DrawEllipse(pal.DotHaloBrush, null, new Point(Center, Center), 4.8 + (pulse * 1.1), 4.8 + (pulse * 1.1));
                dc.Pop();

                _starRotate.Angle = isStatic ? 15.0 : pulse * 45.0;
                dc.PushTransform(_starRotate);
                dc.PushOpacity(op);
                dc.DrawLine(pal.DotFlareCrossPen, new Point(Center - arm, Center), new Point(Center + arm, Center));
                dc.DrawLine(pal.DotFlareCrossPen, new Point(Center, Center - arm), new Point(Center, Center + arm));
                dc.Pop();
                dc.Pop();
                break;
            }
            case ModelTierKind.GptPersist:
            {
                // Expanding aqua sonar ring locked to 4.4s cycle with smooth fade-in from 0.0
                // (prevents 0 -> 0.88 flash at phase = 0.0!)
                var ringT = isStatic ? 0.42 : Math.Clamp(phase / 0.72, 0.0, 1.0);
                var eased = 1.0 - Math.Pow(1.0 - ringT, 2.2);
                var radius = 2.8 + (eased * 4.4);
                var op = ComputePersistSonarOpacity(phase, isStatic);
                if (op > 0.02)
                {
                    dc.PushOpacity(op);
                    dc.DrawEllipse(null, pal.DotRingPen, new Point(Center, Center), radius, radius);
                    dc.Pop();
                }
                break;
            }
            case ModelTierKind.GptUltra:
            {
                // Velvety cosmic violet radial aura pulsing smoothly
                var radius = 5.0 + (pulse * 2.2);
                var op = 0.62 + (pulse * 0.36);
                dc.PushOpacity(op);
                dc.DrawEllipse(pal.DotHaloBrush, null, new Point(Center, Center), radius, radius);
                dc.Pop();
                break;
            }
            case ModelTierKind.GptMax:
            {
                // Radiant champagne-gold & rose-copper solar halo
                var radius = 5.2 + (pulse * 2.1);
                var op = 0.72 + (pulse * 0.28);
                dc.PushOpacity(op);
                dc.DrawEllipse(pal.DotHaloBrush, null, new Point(Center, Center), radius, radius);
                dc.Pop();
                break;
            }
        }
    }

    internal static double ComputePersistSonarOpacity(double phase, bool isStatic)
    {
        if (isStatic) return 0.52;
        if (phase < 0.0 || phase > 0.72) return 0.0;
        var ringT = Math.Clamp(phase / 0.72, 0.0, 1.0);
        var eased = 1.0 - Math.Pow(1.0 - ringT, 2.2);
        var fadeIn = ModelTierFxLayer.Smoothstep(0.0, 0.09, phase);
        return fadeIn * (1.0 - eased) * 0.88;
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
}

/// <summary>
/// Subtle translucent white glint sweeping across a special-tier row's borderless <c>Generating</c>/<c>Thinking</c>
/// phase pill in exact 4.4s master-clock unison. Zero allocations, 0% CPU when ReducedMotion.
/// </summary>
internal sealed class ModelTierPhaseGlint : FrameworkElement
{
    private readonly TranslateTransform _glintShift = new();
    private ModelTierKind _tier = ModelTierKind.None;
    private bool _lightSurface;
    private RectangleGeometry? _clip;
    private double _clipW = -1.0;
    private double _clipH = -1.0;

    public ModelTierPhaseGlint()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    public void Configure(ModelTierKind tier, bool lightSurface)
    {
        if (_tier == tier && _lightSurface == lightSurface) return;
        _tier = tier;
        _lightSurface = lightSurface;
        Visibility = tier == ModelTierKind.None ? Visibility.Collapsed : Visibility.Visible;
        InvalidateVisual();
    }

    internal static (double Opacity, double X, double GlintW) ComputeGlintFrame(double w, double phase)
    {
        if (phase < 0.0 || phase > 0.76)
        {
            var gwOff = Math.Max(14.0, w * 0.58);
            return (0.0, w + gwOff, gwOff);
        }

        var t = Math.Clamp(phase / 0.76, 0.0, 1.0);
        var op = ModelTierFxLayer.Smoothstep(0.0, 0.20, t) * ModelTierFxLayer.Smoothstep(0.0, 0.22, 1.0 - t);
        var glintW = Math.Max(14.0, w * 0.58);
        var x = (-glintW) + ((w + (glintW * 2.0)) * t);
        return (op * 0.85, x, glintW);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_tier == ModelTierKind.None || MotionPreferences.IsReducedMotion) return;
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 4.0 || h < 4.0) return;

        var pal = ModelTierPalette.Get(_tier, _lightSurface);
        if (pal is null) return;

        var phase = ModelTierFxClock.NormalizedPhase;
        var (op, x, glintW) = ComputeGlintFrame(w, phase);
        if (op <= 0.015) return;

        if (_clip is null || Math.Abs(_clipW - w) > 0.1 || Math.Abs(_clipH - h) > 0.1)
        {
            _clipW = w;
            _clipH = h;
            _clip = new RectangleGeometry(new Rect(0, 0, w, h), 5.0, 5.0);
            _clip.Freeze();
        }

        dc.PushClip(_clip);
        _glintShift.X = x;
        dc.PushTransform(_glintShift);
        dc.PushOpacity(op);
        dc.DrawRectangle(pal.PhaseGlintBrush, null, new Rect(0, 0, glintW, h));
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;
}
