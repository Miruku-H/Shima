using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Shima.Core;
using static Shima.Rendering.Calligraphy;

namespace Shima.Rendering;

public sealed class BootGreetingView : FrameworkElement
{
    internal static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(BootGreetingView),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    internal double Progress => (double)GetValue(ProgressProperty);
    internal string Greeting { get; private set; } = "";
    internal Rect InkBounds => _letters?.BoundsInTargetPill ?? Rect.Empty;
    private CalligraphySet? _letters;
    private Pen? _pen;

    internal void Prepare(string greeting)
    {
        Stop();
        if (Greeting == greeting) return;
        Greeting = greeting;
        AutomationProperties.SetName(this, greeting);
        var latin = greeting.StartsWith("Good ", StringComparison.Ordinal)
            || greeting.StartsWith("Hello ", StringComparison.Ordinal);
        var strokes = new Lettering(latin);
        foreach (var ch in greeting) strokes.Append(ch);
        Width = Math.Max(176, Math.Ceiling(strokes.Advance + 40));
        _letters = CompileCalligraphySet(strokes.Paths, 1, MakePen(Brushes.Black), Width / 2, 20);
        InvalidateVisual();
    }

    private static Pen MakePen(Brush brush)
    {
        var pen = new Pen(brush, 1.85)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        return pen;
    }

    internal void SetInk(Brush brush)
    {
        if (_pen?.Brush == brush) return;
        _pen = MakePen(brush);
        InvalidateVisual();
    }

    internal AnimationClock? Play()
    {
        if (MotionPreferences.IsReducedMotion) return null;
        // Include the opening pause in the clock so the prewarmed final frame never flashes.
        var animation = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop,
            KeyFrames =
            {
                new LinearDoubleKeyFrame(0, TimeSpan.Zero),
                new LinearDoubleKeyFrame(0, TimeSpan.FromSeconds(.26)),
                new SplineDoubleKeyFrame(1, TimeSpan.FromSeconds(2.35), new KeySpline(.27, .08, .68, .98)),
            },
        };
        var clock = animation.CreateClock();
        ApplyAnimationClock(ProgressProperty, clock);
        clock.Controller!.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
        return clock;
    }

    internal void Stop() => BeginAnimation(ProgressProperty, null);

    protected override void OnRender(DrawingContext dc)
    {
        if (_letters is null || _pen is null || Progress <= 0) return;
        Geometry? ink = Progress >= 1 ? _letters.FullGeometry :
            BuildPartialGeometry(_letters, Progress * _letters.TotalVirtualLength, out _, out _);
        if (ink != null) dc.DrawGeometry(null, _pen, ink);
    }

    // Original pen paths. Latin letters join on the rising exit at y=14.
    // Each stroke ends with a short pen lift, with a longer pause between words or characters.
    private sealed class Lettering(bool latin)
    {
        internal readonly List<(PathFigure Figure, double PauseAfter)> Paths = new();
        internal double Advance { get; private set; }
        private bool _yearStarted;

        private Point P(double x, double y) => new(Advance + x + (latin ? (19 - y) * .17 : 0), y);

        private void Stroke(double x, double y, params double[] points)
        {
            var f = new PathFigure { StartPoint = P(x, y), IsFilled = false };
            for (var i = 0; i < points.Length; i += 6)
                f.Segments.Add(new BezierSegment(P(points[i], points[i+1]), P(points[i+2], points[i+3]),
                    P(points[i+4], points[i+5]), true));
            Paths.Add((f, latin ? 0 : 4));
        }

        private void Lift(double length) => Paths[^1] = (Paths[^1].Figure, length);

        internal void Append(char ch)
        {
            if (ch is '2' or '0' or '7')
            {
                // Leave a little air after the Chinese greeting. English already has a space.
                if (!latin && !_yearStarted) Advance += 4;
                _yearStarted = true;
                var y = latin ? 0 : 2;
                switch (ch)
                {
                    case '2':
                        Stroke(1,6+y, 2,0+y,12,-1+y,13,4+y, 14,9+y,5,14+y,0,19+y,
                            4,18+y,10,20+y,14,18+y);
                        break;
                    case '0':
                        Stroke(9,1+y, 4,0+y,0,6+y,1,14+y, 2,22+y,11,21+y,13,12+y,
                            15,5+y,13,1+y,9,1+y);
                        break;
                    case '7':
                        Stroke(0,3+y, 3,1+y,10,3+y,14,1+y, 10,7+y,5,14+y,4,20+y);
                        break;
                }
                Lift(8);
                Advance += 17;
                return;
            }
            if (!latin)
            {
                Han(ch);
                Lift(14);
                Advance += 29;
                return;
            }
            switch (ch)
            {
                case ' ': Lift(24); Advance += 9; break;
                case 'H':
                    Stroke(-1,5, 2,0,7,-1,6,4, 5,9,3,17,1,19);
                    Lift(4);
                    Stroke(0,12, 6,11,11,9,17,10);
                    Lift(4);
                    Stroke(17,1, 16,5,12,14,13,18, 14,21,18,17,20,14);
                    Advance += 20; break;
                case 'l':
                    Stroke(0,14, 4,10,8,1,5,1, 2,1,0,11,1,16, 2,21,6,19,10,14);
                    Advance += 10; break;
                case 'G':
                    Stroke(15,7, 20,-2,6,-1,2,10, -2,22,11,22,15,11, 15,15,14,24,10,25,
                        5,26,8,20,13,18, 16,17,18,16,20,14);
                    Advance += 20; break;
                case 'o':
                    Stroke(0,14, 2,7,10,7,9,14, 8,21,0,21,0,15, 0,10,6,7,8,10, 9,12,10,14,12,14);
                    Advance += 12; break;
                case 'a': case 'd': case 'g':
                    Stroke(0,14, 3,7,10,8,9,12, 8,17,1,23,0,16, 0,13,3,8,9,10);
                    if (ch == 'd')
                        Stroke(9,10, 13,6,14,-2,11,1, 9,3,8,13,9,17, 10,21,12,18,14,14);
                    else if (ch == 'g')
                        Stroke(9,10, 9,19,10,28,4,27, -2,25,7,19,11,17, 12,16,13,15,14,14);
                    else Stroke(9,10, 8,18,10,23,14,14);
                    Advance += 14; break;
                case 'm': case 'n': case 'h':
                    if (ch == 'h') Stroke(0,14, 9,3,4,-4,2,3, 1,7,2,15,2,19);
                    else Stroke(0,14, 3,7,3,8,2,19);
                    Advance += 2;
                    if (ch == 'm')
                    {
                        Stroke(0,19, 3,6,9,6,7,19);
                        Advance += 7;
                    }
                    Stroke(0,19, 2,10,9,5,8,14, 7,21,10,20,13,14);
                    Advance += 13; break;
                case 'r':
                    Stroke(0,14, 5,4,1,9,5,10, 9,10,4,15,7,18, 9,20,11,17,12,14);
                    Advance += 12; break;
                case 'i':
                    Stroke(0,14, 4,6,3,10,2,15, 1,21,6,20,9,14);
                    Lift(4); Stroke(3,5, 3,5,3.2,4.6,3.3,4.4);
                    Lift(4); Advance += 9; break;
                case 'e':
                    Stroke(0,14, 11,14,8,6,3,10, -4,16,4,25,11,14);
                    Advance += 11; break;
                case 'v':
                    Stroke(0,14, 4,2,3,18,5,19, 7,20,12,9,9,9, 7,9,10,14,13,14);
                    Advance += 13; break;
                case 'f':
                    Stroke(0,14, 14,1,6,-5,4,4, 3,9,3,29,6,27, 10,25,5,17,4,15, 7,16,10,16,12,14);
                    Advance += 12; break;
                case 't':
                    Stroke(0,14, 4,10,6,4,5,4, 4,4,2,14,4,18, 6,21,10,16,11,14);
                    Lift(5); Stroke(0,10, 3,10,7,9,9,9);
                    Lift(4); Advance += 11; break;
            }
        }

        private void Han(char ch)
        {
            switch (ch)
            {
                case '你':
                    Stroke(8,1, 7,4,4,9,0,12);
                    Stroke(5,8, 5,13,5,19,5,24);
                    Stroke(14,1, 13,4,11,8,8,10);
                    Stroke(12,6, 16,6,20,5,24,5, 23,7,22,9,21,10);
                    Stroke(16,9, 16,13,17,20,16,23, 15,24,13,23,12,22);
                    Stroke(11,13, 10,16,9,18,7,20);
                    Stroke(20,13, 22,15,24,18,24,20);
                    break;
                case '早':
                    Stroke(5,2, 5,4,5,9,5,12);
                    Stroke(5,2, 9,2,15,1,19,1, 19,5,18,9,18,12);
                    Stroke(5,7, 9,7,12,6,17,6);
                    Stroke(5,12, 10,11,14,11,18,11);
                    Stroke(1,17, 8,16,17,16,23,16);
                    Stroke(12,12, 12,15,12,20,12,24);
                    break;
                case '上':
                    Stroke(11,1, 11,7,11,16,11,22);
                    Stroke(11,10, 15,9,18,9,21,9);
                    Stroke(1,23, 7,22,16,22,23,22);
                    break;
                case '下':
                    Stroke(1,3, 8,2,17,2,23,2);
                    Stroke(11,3, 11,10,11,17,11,24);
                    Stroke(14,9, 17,10,20,12,22,14);
                    break;
                case '午':
                    Stroke(8,1, 7,4,5,8,2,10);
                    Stroke(6,5, 10,5,16,4,21,4);
                    Stroke(1,14, 8,13,17,13,23,13);
                    Stroke(12,5, 12,11,12,18,12,24);
                    break;
                case '好':
                    Stroke(6,1, 5,6,4,10,2,14, 5,16,8,18,10,21);
                    Stroke(10,7, 9,14,6,20,1,23);
                    Stroke(0,10, 4,9,8,8,11,7);
                    Stroke(13,3, 16,3,20,2,22,2, 21,5,19,7,17,9);
                    Stroke(17,9, 18,13,19,20,18,23, 17,24,15,23,14,22);
                    Stroke(11,14, 15,13,20,13,24,13);
                    break;
                case '晚':
                    Stroke(1,5, 1,8,1,15,1,19);
                    Stroke(1,5, 3,5,5,4,6,4, 6,9,6,14,6,18);
                    Stroke(1,11, 2,11,4,10,6,10);
                    Stroke(1,17, 3,17,4,16,6,16);
                    Stroke(14,0, 13,3,11,6,8,8);
                    Stroke(12,3, 14,3,17,2,19,2, 18,4,17,6,15,8);
                    Stroke(10,9, 10,11,10,13,10,15);
                    Stroke(10,9, 14,8,18,8,22,8, 22,10,21,12,21,14);
                    Stroke(10,15, 14,14,17,14,21,14);
                    Stroke(16,9, 16,15,13,21,7,24);
                    Stroke(17,15, 17,18,16,23,18,23, 23,24,24,23,24,19);
                    break;
                case '夜':
                    Stroke(10,0, 11,1,12,2,13,3);
                    Stroke(1,5, 8,4,17,4,23,4);
                    Stroke(8,7, 6,11,4,14,1,16);
                    Stroke(5,12, 5,16,5,20,5,24);
                    Stroke(15,6, 13,10,11,13,8,15);
                    Stroke(13,10, 16,9,19,9,21,9, 19,15,15,21,9,24);
                    Stroke(15,12, 16,13,16,13,17,14);
                    Stroke(11,14, 14,19,18,22,24,23);
                    break;
                case '深':
                    Stroke(2,2, 3,3,4,3,5,5);
                    Stroke(1,9, 2,10,3,10,4,12);
                    Stroke(2,22, 3,20,4,17,5,15);
                    Stroke(9,3, 9,4,8,6,8,7);
                    Stroke(9,3, 13,3,18,2,23,2, 23,3,22,4,21,6);
                    Stroke(13,6, 12,8,11,9,9,10);
                    Stroke(18,6, 20,7,21,8,22,10);
                    Stroke(8,14, 13,13,19,13,23,13);
                    Stroke(15,10, 15,15,15,20,15,24);
                    Stroke(14,14, 12,17,10,20,7,22);
                    Stroke(16,14, 18,17,21,20,24,21);
                    break;
                case '了':
                    Stroke(3,3, 9,2,15,2,21,2, 18,5,15,8,12,10);
                    Stroke(12,10, 13,14,14,21,12,23, 11,24,9,23,7,21);
                    break;
            }
        }
    }
}
