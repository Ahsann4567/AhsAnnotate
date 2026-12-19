using AhsAnnotate.Models;
using AhsAnnotate.Services;

// Headless assertions for pure logic. Exit 1 on first failure count > 0.
int failures = 0;
void Check(bool ok, string name)
{
    if (!ok) { failures++; Console.WriteLine($"FAIL: {name}"); }
    else Console.WriteLine($"ok: {name}");
}
void Eq(double actual, double expected, string name) =>
    Check(Math.Abs(actual - expected) < 1e-9, $"{name} (got {actual}, want {expected})");

// ----- Slide-changer continuity: portrait A4 at Fit Width -----
// A4 = 595x842 pt. Viewport 1920x1080: Fit Width scale = 1920/595,
// scaled height ~2717 > viewport, so only part of the page shows.
double vw = 1920, vh = 1080, a4w = 595, a4h = 842;
var (scale, fitX, fitY) = ViewGeometry.FitWidth(vw, vh, a4w, a4h, 0.15, 9);
Eq(fitX, 0, "A4 Fit Width x flush");
Eq(fitY, 0, "A4 Fit Width top flush");
double scaledH = a4h * scale;
Check(scaledH > vh, "A4 scaled taller than viewport");

// Next: top of next page flush with viewport top — nothing skipped.
Eq(ViewGeometry.ContinuationOffsetY(vh, a4h, scale, +1), 0,
   "next lands flush at top");
// Previous: bottom of previous page flush with viewport bottom.
double prevY = ViewGeometry.ContinuationOffsetY(vh, a4h, scale, -1);
Eq(prevY + scaledH, vh, "prev lands flush at bottom (no gap)");
// Symmetric round trip: bottom of page N -> next top -> prev bottom.
Eq(prevY, vh - scaledH, "prev offset exact");
// Old behaviour (keep offset) would have hidden the next page's top:
// from bottom-flush offset, kept offset != 0.
Check(vh - scaledH != 0, "kept-offset landing would gap (regression guard)");

// Different next-page height (mixed sizes) still flush.
Eq(ViewGeometry.ContinuationOffsetY(vh, 1200, scale, +1), 0,
   "taller next page flush top");
Eq(ViewGeometry.ContinuationOffsetY(vh, 1200, scale, -1) + 1200 * scale, vh,
   "taller prev page flush bottom");

// Short page (landscape slide fits height): centred both ways.
double slideScale = vw / 960; // 960x540 slide at fit width
Eq(ViewGeometry.ContinuationOffsetY(vh, 540, slideScale, +1),
   ViewGeometry.ContinuationOffsetY(vh, 540, slideScale, -1),
   "short page centred either direction");
Eq(ViewGeometry.ContinuationOffsetY(vh, 540, slideScale, +1), 0,
   "exact-fit slide flush");

// Entry direction: adjacent = continuation, jump = top, stay = 0.
Check(ViewGeometry.EntryDirectionFor(3, 4) == 1, "step next");
Check(ViewGeometry.EntryDirectionFor(3, 2) == -1, "step prev");
Check(ViewGeometry.EntryDirectionFor(3, 9) == 1, "jump forward to top");
Check(ViewGeometry.EntryDirectionFor(9, 3) == 1, "jump backward to top");
Check(ViewGeometry.EntryDirectionFor(3, 3) == 0, "stay put");

// Clamp still guards the landing (no blank beyond edges).
var (_, clampedY) = ViewGeometry.ClampOffset(vw, vh, a4w, a4h, scale, 0, prevY);
Eq(clampedY, prevY, "prev landing inside clamp range");

// ----- Front five palette -----
var defaults = InkPalette.NormalizePalette(null);
Check(defaults.Count == 5, "five slots");
Check(defaults[0] == "#FFFFFFFF" && defaults[1] == "#FFFACC15" &&
      defaults[2] == "#FF22C55E" && defaults[3] == "#FFEC4899" &&
      defaults[4] == "#FF3B82F6", "defaults white/yellow/green/pink/blue");
var custom = InkPalette.NormalizePalette(
    new[] { "#112233", "junk", "#FF0000" });
Check(custom[0] == "#FF112233", "custom slot kept canonical");
Check(custom[1] == defaults[1], "invalid slot falls back to its default");
Check(custom[2] == "#FFFF0000", "short hex canonicalised");
Check(custom[3] == defaults[3] && custom[4] == defaults[4],
      "missing slots default");
Check(InkPalette.SlotOf(defaults, "#facc15") == 1, "slot lookup");
Check(InkPalette.SlotOf(defaults, "#123456") == -1, "non-slot colour");
Check(InkPalette.NormalizeSlot(9) == 4 && InkPalette.NormalizeSlot(-2) == 0,
      "slot clamp");

// ----- Per-tool thickness -----
Eq(InkPalette.ClampPenThickness(0), InkPalette.PenThicknessMin, "pen min");
Eq(InkPalette.ClampPenThickness(99), InkPalette.PenThicknessMax, "pen max");
Eq(InkPalette.ClampPenThickness(double.NaN),
   InkPalette.PenThicknessDefault, "pen NaN default");
Eq(InkPalette.ClampHighlighterThickness(1),
   InkPalette.HighlighterThicknessMin, "highlighter min");
Eq(InkPalette.ClampHighlighterThickness(99),
   InkPalette.HighlighterThicknessMax, "highlighter max");
Check(InkPalette.HighlighterThicknessDefault == 14,
      "highlighter default = old fixed width");
Check(InkPalette.MatchingPresetIndex(InkPalette.PenThicknessPresets, 4.5) == 1,
      "pen preset match lights middle circle");
Check(InkPalette.MatchingPresetIndex(InkPalette.PenThicknessPresets, 3.0) == -1,
      "in-between slider value lights no circle");
Check(InkPalette.MatchingPresetIndex(
        InkPalette.HighlighterThicknessPresets, 20.0) == 1,
      "highlighter preset match");
Check(InkPalette.PreviewDotDiameter(0.8) >= 3 &&
      InkPalette.PreviewDotDiameter(32) <= 38 &&
      InkPalette.PreviewDotDiameter(5) > InkPalette.PreviewDotDiameter(2),
      "preview dot grows, clamped");


// ----- Exact slide background colour + sticky page colour -----
// BGRA buffer: background #123456 everywhere, different content in
// the middle, a minority of off-colour edge pixels (anti-aliasing /
// a logo in the corner). Exact sampling must return #FF123456
// itself, never an averaged neighbour.
{
    int W = 200, H = 120, stride = W * 4;
    var px = new byte[stride * H];
    void SetPx(int x, int y, byte r, byte g, byte b, byte a = 255)
    {
        int i = y * stride + x * 4;
        px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = a;
    }
    for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++) SetPx(x, y, 0x12, 0x34, 0x56);
    for (int y = 30; y < 90; y++)
        for (int x = 40; x < 160; x++) SetPx(x, y, 0xFF, 0xFF, 0xFF);
    for (int x = 0; x < 30; x++) SetPx(x, 0, 0xFE, 0xDC, 0xBA); // corner logo strip
    for (int x = 0; x < W; x += 7) SetPx(x, H - 1, 0x10, 0x30, 0x50); // edge noise
    Check(ColorMath.ExactBorderColor(px, W, H, stride) == "#FF123456",
          "exact edge colour, no averaging");
    Check(ColorMath.DominantBorderColor(px, W, H, stride) == "#FF123456",
          "dominant alias is exact too");
    // Dark slide, exact black-ish custom colour.
    for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++) SetPx(x, y, 0x0B, 0x12, 0x20);
    Check(ColorMath.ExactBorderColor(px, W, H, stride) == "#FF0B1220",
          "exact dark slide colour");
    Check(ColorMath.ExactBorderColor(null, 0, 0, 0) == "#FFFFFFFF",
          "empty bitmap falls back to white");
    // Sticky rule preserved: manual colour wins for subsequent pages,
    // before any manual pick the slide colour is used.
    Check(ColorMath.ResolvePageFill(null, "#FF123456") == "#FF123456",
          "no manual pick: slide colour");
    Check(ColorMath.ResolvePageFill("#FFAA0000", "#FF123456") == "#FFAA0000",
          "manual pick sticks over slide colour");
    Check(ColorMath.ResolvePageFill("junk", null) == "#FFFFFFFF",
          "invalid sticky falls back to white");
}

// ----- Lasso selection: point-in-polygon -----
{
    // Concave L-shaped lasso.
    var lasso = new List<InkPoint>
    {
        new(0, 0), new(100, 0), new(100, 40), new(40, 40),
        new(40, 100), new(0, 100)
    };
    Check(LassoGeometry.Contains(lasso, 20, 20), "lasso: inside top bar");
    Check(LassoGeometry.Contains(lasso, 20, 80), "lasso: inside leg");
    Check(!LassoGeometry.Contains(lasso, 80, 80), "lasso: concave notch outside");
    Check(!LassoGeometry.Contains(lasso, 150, 20), "lasso: far outside");
    Check(LassoGeometry.Contains(lasso, 100, 20), "lasso: boundary counts inside");
    Check(LassoGeometry.Area(lasso) == 100 * 40 + 40 * 60, "lasso area");
    Check(!LassoGeometry.Contains(new List<InkPoint> { new(0, 0), new(1, 1) }, 0, 0),
          "degenerate lasso contains nothing");

    Stroke Free(params (double X, double Y)[] pts) => new()
    {
        Kind = ShapeKind.Freehand,
        Points = pts.Select(p => new InkPoint(p.X, p.Y)).ToList()
    };
    var inside = Free((10, 10), (30, 15), (20, 30));
    var crossing = Free((20, 20), (90, 90));       // one end in the notch
    var outside = Free((70, 70), (90, 90));
    var rectIn = new Stroke
    {
        Kind = ShapeKind.Rectangle,
        Points = { new InkPoint(5, 50), new InkPoint(35, 90) }
    };
    var ellipseOut = new Stroke
    {
        Kind = ShapeKind.Ellipse,
        Points = { new InkPoint(55, 55), new InkPoint(95, 95) }
    };
    var picked = LassoGeometry.SelectInside(
        new[] { inside, crossing, outside, rectIn, ellipseOut }, lasso);
    Check(picked.Count == 2 && picked.Contains(inside) && picked.Contains(rectIn),
          "lasso selects fully-inside stroke + shape only");
}

// ----- Intelligent identification: synthetic rough shapes -----
{
    List<InkPoint> Rough(IEnumerable<(double X, double Y)> pts, double wobble = 1.6)
    {
        int i = 0;
        return pts.Select(p => new InkPoint(
            p.X + wobble * Math.Sin(i * 1.7), p.Y + wobble * Math.Cos(i++ * 2.3))).ToList();
    }
    IEnumerable<(double, double)> EllipsePts(double cx, double cy, double rx, double ry, int n = 60)
    {
        for (int i = 0; i <= n; i++)
        {
            double t = i * 2 * Math.PI / n;
            yield return (cx + rx * Math.Cos(t), cy + ry * Math.Sin(t));
        }
    }
    IEnumerable<(double, double)> BoxPts(double x0, double y0, double x1, double y1, int per = 16)
    {
        for (int i = 0; i < per; i++) yield return (x0 + (x1 - x0) * i / per, y0);
        for (int i = 0; i < per; i++) yield return (x1, y0 + (y1 - y0) * i / per);
        for (int i = 0; i < per; i++) yield return (x1 - (x1 - x0) * i / per, y1);
        for (int i = 0; i <= per; i++) yield return (x0, y1 - (y1 - y0) * i / per);
    }
    IEnumerable<(double, double)> SegPts((double X, double Y) a, (double X, double Y) b, int n = 18)
    {
        for (int i = 0; i < n; i++)
            yield return (a.X + (b.X - a.X) * i / n, a.Y + (b.Y - a.Y) * i / n);
    }

    var circle = ShapeRecognition.Recognize(Rough(EllipsePts(100, 100, 55, 55)));
    Check(circle?.Kind == ShapeKind.Circle, "rough circle snaps to circle");
    Check(circle is { } c && Math.Abs(c.A.X - 100) < 4 && Math.Abs(c.B.X - c.A.X - 55) < 5,
          "circle centre/radius recovered");

    var ellipse = ShapeRecognition.Recognize(Rough(EllipsePts(120, 80, 90, 38)));
    Check(ellipse?.Kind == ShapeKind.Ellipse, "rough ellipse snaps to ellipse");

    var rect = ShapeRecognition.Recognize(Rough(BoxPts(20, 30, 220, 110)));
    Check(rect?.Kind == ShapeKind.Rectangle, "rough rectangle snaps to rectangle");

    var square = ShapeRecognition.Recognize(Rough(BoxPts(40, 40, 150, 150)));
    Check(square?.Kind == ShapeKind.Square, "rough square snaps to square");
    Check(square is { } sq && Math.Abs((sq.B.X - sq.A.X) - (sq.B.Y - sq.A.Y)) < 0.01,
          "snapped square sides equal");

    var triPts = SegPts((100, 20), (190, 150))
        .Concat(SegPts((190, 150), (10, 150)))
        .Concat(SegPts((10, 150), (100, 20)));
    var triangle = ShapeRecognition.Recognize(Rough(triPts));
    Check(triangle?.Kind == ShapeKind.Triangle, "rough triangle snaps to triangle");

    var line = ShapeRecognition.Recognize(Rough(SegPts((10, 90), (210, 30), 40), 1.2));
    Check(line?.Kind == ShapeKind.Line, "rough straight stroke snaps to line");

    // One-stroke arrow: tail -> tip -> barb end -> tip -> other barb.
    var arrowPts = SegPts((10, 100), (200, 100), 30)
        .Concat(SegPts((200, 100), (165, 78), 10))
        .Concat(SegPts((165, 78), (200, 100), 10))
        .Concat(SegPts((200, 100), (165, 122), 10))
        .Append((165.0, 122.0));
    var arrow = ShapeRecognition.Recognize(Rough(arrowPts, 1.0));
    Check(arrow?.Kind == ShapeKind.Arrow, "one-stroke arrow snaps to arrow");
    Check(arrow is { } ar && Math.Abs(ar.B.X - 200) < 6 && Math.Abs(ar.A.X - 10) < 6,
          "arrow tail/tip recovered");

    // Wavy line and scribble and tiny mark stay freehand.
    var wavy = Enumerable.Range(0, 60)
        .Select(i => new InkPoint(i * 4.0, 100 + 26 * Math.Sin(i * 0.45))).ToList();
    Check(ShapeRecognition.Recognize(wavy) == null, "wavy line not snapped");
    var scribble = Enumerable.Range(0, 80)
        .Select(i => new InkPoint(100 + 60 * Math.Sin(i * 1.3),
                                  100 + 55 * Math.Cos(i * 0.71))).ToList();
    Check(ShapeRecognition.Recognize(scribble) == null, "scribble not snapped");
    Check(ShapeRecognition.Recognize(Rough(EllipsePts(20, 20, 5, 5))) == null,
          "tiny circle (letter o) not snapped");

    // Polyline simplification keeps corners, drops straight-run points.
    var poly = SegPts((0, 0), (100, 0), 25)
        .Concat(SegPts((100, 0), (100, 80), 20)).Append((100.0, 80.0))
        .Select(p => new InkPoint(p.Item1, p.Item2)).ToList();
    var simplified = ShapeRecognition.Simplify(poly, 2.5);
    Check(simplified.Count == 3, "polyline simplifies to its corners");
}

// ----- Numeric keypad logic -----
{
    var (e1, f1) = KeypadLogic.PressDigit("3", fresh: true, '1');
    Check(e1 == "1" && !f1, "keypad first digit replaces current slide");
    var (e2, _) = KeypadLogic.PressDigit(e1, false, '2');
    Check(e2 == "12", "keypad appends digits");
    var (e3, _) = KeypadLogic.PressBackspace(e2, false);
    Check(e3 == "1", "keypad backspace");
    var (e4, _) = KeypadLogic.PressBackspace("7", fresh: true);
    Check(e4 == "", "keypad backspace on fresh entry clears");
    Check(KeypadLogic.PressClear().Entry == "", "keypad clear");
    Check(KeypadLogic.PressDigit("0", false, '5').Entry == "5",
          "keypad leading zero dropped");
    Check(KeypadLogic.TargetPage("12", 40) == 11, "keypad go target");
    Check(KeypadLogic.TargetPage("999", 40) == 39, "keypad go clamps to last");
    Check(KeypadLogic.TargetPage("0", 40) == 0, "keypad go clamps to first");
    Check(KeypadLogic.TargetPage("", 40) == null, "keypad empty stays open");
    Check(KeypadLogic.TargetPage("5", 0) == null, "keypad no pages");
}

// ----- v0.4.0 part C: brush pen, finger writing, tabs, project -----

// Brush dynamics: width + opacity follow pressure, ends point.
{
    Check(InkGeometry.WidthScale(0.1, InkProfile.Brush) <
          InkGeometry.WidthScale(0.5, InkProfile.Brush) &&
          InkGeometry.WidthScale(0.5, InkProfile.Brush) <
          InkGeometry.WidthScale(1.0, InkProfile.Brush),
          "brush width grows with pressure");
    Check(InkGeometry.WidthScale(1.0, InkProfile.Brush) >
          InkGeometry.WidthScale(1.0, InkProfile.Standard),
          "brush swells wider than fountain at full pressure");
    Check(InkGeometry.OpacityScale(0.1, InkProfile.Brush) <
          InkGeometry.OpacityScale(1.0, InkProfile.Brush) &&
          InkGeometry.OpacityScale(1.0, InkProfile.Brush) == 1.0,
          "brush opacity dynamics light->opaque");
    Check(InkGeometry.OpacityScale(0.1, InkProfile.Standard) == 1.0,
          "standard ink always opaque");
    Check(InkGeometry.TaperFactor(0, 6, InkProfile.Brush) < 0.1,
          "brush tip tapers to a point");
    Check(InkGeometry.TaperFactor(100, 6, InkProfile.Brush) == 1.0,
          "brush body full width past taper");
    // Straight constant-pressure stroke: pointed ends, fat middle.
    var pts = Enumerable.Range(0, 41)
        .Select(i => new InkPoint(i * 4.0, 100, 0.6)).ToList();
    var sections = InkGeometry.Sections(pts, 6, InkProfile.Brush);
    Check(sections[0].HalfWidth < sections[20].HalfWidth * 0.25,
          "brush start pointed at constant pressure");
    Check(sections[^1].HalfWidth < sections[20].HalfWidth * 0.25,
          "brush end pointed at constant pressure");
    var outline = InkGeometry.RibbonOutline(pts, 6, InkProfile.Brush);
    Check(outline.Max(o => o.X) > pts[^1].X,
          "brush tip flick extends past last sample");
    var slices = InkGeometry.BrushSlices(pts, 6);
    Check(slices.Count == pts.Count - 1, "brush slice per interval");
    Check(Math.Abs(InkGeometry.SliceAlpha(1.0) - 1.0) < 1e-9 &&
          InkGeometry.SliceAlpha(InkGeometry.BrushBaseOpacity) == 0,
          "slice alpha stacking math");
    // Velocity thinning: fast brush stroke is thinner than slow.
    Check(InkDynamics.EffectivePressure(0.6, 3.0, InkProfile.Brush) <
          InkDynamics.EffectivePressure(0.6, 0.2, InkProfile.Brush),
          "fast brush thins, slow brush full");
    Check(InkDynamics.FingerPressure(0) == 0.5 &&
          InkDynamics.FingerPressure(45) > InkDynamics.FingerPressure(25),
          "finger contact-size pressure");
    var sub = InkDynamics.Subdivide(new InkPoint(0, 0, 0.4),
                                    new InkPoint(30, 0, 0.8), 3.0);
    Check(sub.Count == 10 && Math.Abs(sub[^1].X - 30) < 1e-9 &&
          Math.Abs(sub[^1].P - 0.8) < 1e-9,
          "fast finger move subdivided, endpoint exact");
}

// One-finger rule: pen writes, Pointer pans, resting palm inert.
{
    Check(FingerLogic.Decide(ToolKind.Pen, 1, false, false) ==
          FingerAction.Ink, "pen + one finger writes");
    Check(FingerLogic.Decide(ToolKind.Highlighter, 1, false, false) ==
          FingerAction.Ink, "highlighter + one finger writes");
    Check(FingerLogic.Decide(ToolKind.Eraser, 1, false, false) ==
          FingerAction.Ink, "eraser + one finger erases");
    Check(FingerLogic.Decide(ToolKind.Pointer, 1, false, false) ==
          FingerAction.Pan, "pointer + one finger pans/swipes");
    Check(FingerLogic.Decide(ToolKind.Pen, 1, true, false) ==
          FingerAction.TrackOnly,
          "resting palm while stylus writes: no ink");
    Check(FingerLogic.Decide(ToolKind.Pointer, 1, true, false) ==
          FingerAction.TrackOnly,
          "resting palm while stylus writes: no pan");
    Check(FingerLogic.Decide(ToolKind.Pen, 2, false, false) ==
          FingerAction.TrackOnly, "two fingers belong to the duster");
    Check(FingerLogic.Decide(ToolKind.Pen, 1, false, true) ==
          FingerAction.TrackOnly, "no finger ink during slide swap");
    Check(FingerLogic.Decide(ToolKind.Lasso, 1, false, false) ==
          FingerAction.Edit, "lasso + finger edits");
}

// Palm rub after finger writing: landing does not erase, rubbing does,
// lifting returns to pen; stylus writing suppresses throughout.
{
    var palm = new PalmGestureMachine();
    // One finger writing (not a candidate).
    Check(palm.Observe(ToolKind.Pen, 1, 36, false, 100, 100) ==
          PalmPhase.Idle, "finger writing is not a palm candidate");
    // Second finger lands far away: centroid jumps, still no erase.
    Check(palm.Observe(ToolKind.Pen, 2, 36, false, 160, 100) ==
          PalmPhase.Candidate, "second finger landing does not erase");
    // Rub: steady 2 contacts moving.
    palm.Observe(ToolKind.Pen, 2, 36, false, 168, 100);
    Check(palm.Observe(ToolKind.Pen, 2, 36, false, 180, 100) ==
          PalmPhase.Erasing, "two-finger rub erases");
    Check(palm.Observe(ToolKind.Pen, 1, 36, false, 190, 100) ==
          PalmPhase.Erasing, "rub continues to one finger");
    Check(palm.Lift() == ToolKind.Pen && !palm.IsErasing,
          "lift returns to pen");
    // Resting hand while stylus writes never erases.
    var palm2 = new PalmGestureMachine();
    Check(palm2.Observe(ToolKind.Pen, 3, 80, true, 100, 100) ==
          PalmPhase.Idle, "palm suppressed while stylus writes");
    Check(palm2.Observe(ToolKind.Pen, 3, 80, false, 100, 100) ==
          PalmPhase.Erasing, "whole hand erases once stylus lifts");
}

// Tabs: dedupe, close neighbour, titles.
{
    var keys = new List<string> {
        TabLogic.KeyFor(@"C:\Docs\A.pdf"), TabLogic.KeyFor(@"C:\Docs\B.pdf") };
    Check(TabLogic.FindTab(keys, @"c:\docs\a.PDF") == 0,
          "tab dedupe case-insensitive");
    Check(TabLogic.FindTab(keys, @"C:\Docs\C.pdf") == -1, "new doc new tab");
    Check(TabLogic.ActiveAfterClose(1, 1, 3) == 1,
          "close active middle: neighbour slides in");
    Check(TabLogic.ActiveAfterClose(2, 2, 3) == 1,
          "close active last: previous activates");
    Check(TabLogic.ActiveAfterClose(0, 2, 3) == 1,
          "close background tab keeps active (shifted)");
    Check(TabLogic.ActiveAfterClose(0, 0, 1) == -1,
          "close last tab: start screen");
    Check(TabLogic.TitleFor("Lecture 01.pdf", false) == "Lecture 01",
          "tab title strips extension");
    Check(TabLogic.TitleFor("Lecture 01.pdf", true).StartsWith("◆"),
          "project tab marked");
    // Fullscreen ⏪/⏩ wrap: next past last -> first, prev before
    // first -> last; plain steps and degenerate counts stay sane.
    Check(TabLogic.WrapIndex(0, 1, 3) == 1, "next tab steps forward");
    Check(TabLogic.WrapIndex(2, 1, 3) == 0, "next past last wraps to first");
    Check(TabLogic.WrapIndex(0, -1, 3) == 2, "prev before first wraps to last");
    Check(TabLogic.WrapIndex(2, -1, 3) == 1, "prev tab steps back");
    Check(TabLogic.WrapIndex(0, 1, 1) == 0, "single tab wraps to itself");
    Check(TabLogic.WrapIndex(0, 1, 0) == -1, "no tabs: no index");
}

// .ahsa project round-trip: embedded doc, sequence, ink, images, view.
{
    string dir = Path.Combine(Path.GetTempPath(),
                              "ahsannotate-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try
    {
        var sizes = new List<(double, double)> { (595, 842), (595, 842) };
        var pages = PageSequence.Default(sizes);
        var blank = PageEntry.Blank(595, 842, "#FF112233");
        var shot = PageEntry.Image(595, 335, "shot1.png");
        pages.Insert(1, blank);
        pages.Add(shot);
        var strokes = new List<Stroke>
        {
            new() { PageId = pages[0].Id, Color = "#FFDC2626", Width = 5.7,
                    Pen = PenType.Brush,
                    Points = { new InkPoint(10, 20, 0.3),
                               new InkPoint(60, 24, 0.9),
                               new InkPoint(110, 20, 0.4) } },
            new() { PageId = blank.Id, Kind = ShapeKind.Rectangle,
                    Color = "#FF2563EB", Width = 3,
                    Points = { new InkPoint(5, 5), new InkPoint(50, 40) } },
            new() { PageId = shot.Id, Color = "#FF16A34A", Width = 3,
                    Points = { new InkPoint(1, 2, 0.5) } },
        };
        byte[] pdfBytes = { 0x25, 0x50, 0x44, 0x46, 1, 2, 3, 4, 5 };
        byte[] pngBytes = { 0x89, 0x50, 0x4E, 0x47, 9, 8, 7 };
        string path = Path.Combine(dir, "lesson.ahsa");
        ProjectFile.Save(path, new ProjectData
        {
            Manifest = new ProjectManifest
            {
                AppVersion = "0.4.0", DisplayName = "Lesson.pdf",
                SourceName = "Lesson.pdf", SourceKind = "pdf",
                CurrentPage = 2, ViewScale = 2.5,
                ViewOffsetX = -40, ViewOffsetY = -900,
            },
            DocumentBytes = pdfBytes,
            Pages = pages,
            Strokes = strokes,
            PageImages = new() { ["shot1.png"] = pngBytes },
        });
        Check(File.Exists(path) && !File.Exists(path + ".tmp"),
              "project saved atomically");
        var loaded = ProjectFile.Load(path, sizes);
        Check(loaded.DocumentBytes.SequenceEqual(pdfBytes),
              "embedded PDF bytes round-trip");
        Check(loaded.Pages.Count == 4 &&
              loaded.Pages[1].Id == blank.Id &&
              loaded.Pages[1].FillColor == "#FF112233" &&
              loaded.Pages[3].ImageFile == "shot1.png",
              "page sequence round-trip (blank + image page)");
        Check(loaded.Strokes.Count == 3 &&
              loaded.Strokes[0].Pen == PenType.Brush &&
              loaded.Strokes[0].Points.Count == 3 &&
              Math.Abs(loaded.Strokes[0].Points[1].P - 0.9) < 1e-9 &&
              loaded.Strokes[1].Kind == ShapeKind.Rectangle,
              "editable ink round-trip (brush, shape, pressure)");
        Check(loaded.PageImages.TryGetValue("shot1.png", out var img) &&
              img.SequenceEqual(pngBytes), "page image round-trip");
        Check(loaded.Manifest.CurrentPage == 2 &&
              loaded.Manifest.ViewScale == 2.5 &&
              loaded.Manifest.ViewOffsetY == -900,
              "manifest page/view round-trip");
        Check(loaded.Warnings.Count == 0, "clean project no warnings");
        // Re-save loaded data (edit on another PC) and reload: stable.
        loaded.Strokes.Add(new Stroke
        {
            PageId = loaded.Pages[0].Id, Width = 3,
            Points = { new InkPoint(200, 200, 0.5) }
        });
        ProjectFile.Save(path, loaded);
        var reloaded = ProjectFile.Load(path, sizes);
        Check(reloaded.Strokes.Count == 4, "re-edit + re-save round-trip");
        // Not a project / damaged files fail with a clear error.
        string junk = Path.Combine(dir, "junk.ahsa");
        File.WriteAllText(junk, "not a zip");
        bool threw = false;
        try { ProjectFile.Load(junk, sizes); }
        catch (Exception) { threw = true; }
        Check(threw, "damaged project rejected");
        Check(ProjectFile.IsProjectPath("x.ANYINK") &&
              ProjectFile.IsProjectPath("x.AHSA") &&
              !ProjectFile.IsProjectPath("x.pdf"),
              "project extension check (.anyink + legacy .ahsa)");
        Check(ProjectFile.Extension == ".anyink" &&
              loaded.Manifest.Format == ProjectFile.FormatName,
              "new projects save as .anyink / AnyInk.Project");
    }
    finally
    {
        try { Directory.Delete(dir, recursive: true); } catch { }
    }
}

// Shell: .anyink (+ legacy .ahsa) open-with keys mirror the PDF ones.
{
    Check(ShellLogic.ProjectOpenWithKey.EndsWith(@".anyink\OpenWithProgids"),
          "anyink open-with registry key");
    Check(ShellLogic.LegacyProjectOpenWithKey.EndsWith(@".ahsa\OpenWithProgids"),
          "legacy ahsa open-with registry key");
    Check(ShellLogic.ProgId == "AnyInk.PDF" &&
          ShellLogic.PdfIconFileName == "pdf.ico" &&
          ShellLogic.IconFileValue(@"C:\Icons\pdf.ico") ==
              "\"C:\\Icons\\pdf.ico\",0",
          "PDF ProgId + PDF icon value");
    Check(ShellLogic.OpenCommand(@"C:\A B\AnyInk.exe") ==
          "\"C:\\A B\\AnyInk.exe\" \"%1\"", "open command quoting");
}


// ----- v0.5.0: thumbnail drag reorder + updater asset compat -----
{
    var sizes = Enumerable.Repeat((595.0, 842.0), 5).ToList();
    var pages = PageSequence.Default(sizes);
    var ink = new Stroke { PageId = pages[4].Id, Width = 3,
                           Points = { new InkPoint(1, 1) } };
    // Slide 5 -> position 1; current was slide 1, shifts to index 1.
    int cur = PageSequence.MovePage(pages, 4, 0, 0);
    Check(cur == 1 && pages[0].OriginalIndex == 4 &&
          pages[1].OriginalIndex == 0,
          "drag slide 5 to 1 reorders, current follows its page");
    Check(PageSequence.StrokesFor(new List<Stroke> { ink }, pages[0])
              .Count == 1,
          "ink travels with dragged page (stable id)");
    Check(PageSequence.BuildExportPlan(pages, new List<Stroke> { ink })
              [0].Strokes.Count == 1,
          "export order follows drag reorder");
    // Undo direction: move back 0 -> 4.
    cur = PageSequence.MovePage(pages, 0, 4, cur);
    Check(cur == 0 && pages[4].OriginalIndex == 4 &&
          pages[0].OriginalIndex == 0, "drag undo restores order");
    Check(PageSequence.MovePage(pages, 2, 2, 2) == -1 &&
          PageSequence.MovePage(pages, -1, 2, 2) == -1 &&
          PageSequence.MovePage(pages, 0, 99, 2) == -1,
          "no-op / invalid drag rejected");
    // Current page itself dragged: current index follows it.
    Check(PageSequence.MovePage(pages, 0, 4, 0) == 4,
          "dragging current slide keeps it current");
}
{
    // Updater: AnyInk.exe preferred, legacy AhsAnnotate.exe accepted
    // (old installs match only the legacy name, so releases ship both).
    string json = """
        {"tag_name":"v0.5.0","html_url":"https://github.com/Ahsann4567/AnyInk/releases/tag/v0.5.0",
         "assets":[
          {"name":"AhsAnnotate.exe","size":111,"browser_download_url":"https://github.com/Ahsann4567/AnyInk/releases/download/v0.5.0/AhsAnnotate.exe"},
          {"name":"AnyInk.exe","size":222,"browser_download_url":"https://github.com/Ahsann4567/AnyInk/releases/download/v0.5.0/AnyInk.exe"}]}
        """;
    var r = UpdateService.ParseRelease(json, new AppVersion(0, 4, 0));
    Check(r.Status == UpdateCheckStatus.UpdateAvailable &&
          r.Info!.AssetSize == 222, "updater prefers AnyInk.exe asset");
    string legacyOnly = json.Replace("\"AnyInk.exe\"", "\"AnyInk-Setup.exe\"");
    var r2 = UpdateService.ParseRelease(legacyOnly, new AppVersion(0, 4, 0));
    Check(r2.Status == UpdateCheckStatus.UpdateAvailable &&
          r2.Info!.AssetSize == 111,
          "updater accepts legacy AhsAnnotate.exe asset");
    Check(UpdateService.LegacyAssetName == "AhsAnnotate.exe",
          "legacy asset name pinned for old installs");
}

// ----- Trial v2: thickness range, cursor, prediction -----
Check(InkPalette.PenThicknessMax >= 24 && InkPalette.HighlighterThicknessMax >= 64,
      "slider capacity wide (pen 24 / highlighter 64)");
Check(InkPalette.PenThicknessPresets.All(v =>
        v >= InkPalette.PenThicknessMin && v <= InkPalette.PenThicknessMax) &&
      InkPalette.HighlighterThicknessPresets.All(v =>
        v >= InkPalette.HighlighterThicknessMin &&
        v <= InkPalette.HighlighterThicknessMax),
      "circle presets inside slider range");
Check(InkPalette.PenThicknessPresets[2] >= 4 * InkPalette.PenThicknessPresets[0],
      "large circle visibly much thicker than small");
Check(ChromeLogic.ShouldHideCursor(true, true, 0), "cursor hidden while writing");
Check(!ChromeLogic.ShouldHideCursor(true, false, 1000),
      "cursor visible fullscreen not writing");
Check(ChromeLogic.ShouldHideCursor(true, false, 3000),
      "cursor hides after idle in fullscreen");
Check(!ChromeLogic.ShouldHideCursor(false, false, 60000),
      "cursor never idle-hides windowed");
{
    var pts = new List<InkPoint> { new(0, 0, .5), new(10, 0, .5) };
    var pred = InkSmoothing.PredictPoint(pts);
    Check(pred != null && pred.X > 10 && pred.X <= 24 && Math.Abs(pred.Y) < 1e-9,
          "predicted tip extends along velocity, clamped");
    Check(InkSmoothing.PredictPoint(new List<InkPoint>
        { new(0,0,.5), new(1,0,.5) }) == null,
          "no prediction when hand slow");
    var slow = InkSmoothing.FilterPoint(new InkPoint(0,0,.5), new InkPoint(1,0,.5));
    var fast = InkSmoothing.FilterPoint(new InkPoint(0,0,.5), new InkPoint(30,0,.5));
    Check(slow.X < 0.85 && fast.X > 28,
          "adaptive stabilization: damped slow, near-raw fast");
}


// Live ink final-quality in real time (v0.5.3): sparse mouse
// samples interpolate into a curve, corners preserved.
{
    // Fast mouse: samples 30pt apart on a curve.
    var a = new InkPoint(0, 0, .5);
    var b = new InkPoint(30, 6, .5);
    var c = new InkPoint(56, 24, .5);
    var seg = InkSmoothing.SegmentSamples(a, b, c, isFirst: true);
    Check(seg.Count >= 20, "sparse segment subdivided to ~1pt steps");
    double maxStep = 0; var prevPt = a;
    foreach (var p in seg)
    {
        maxStep = Math.Max(maxStep, Math.Sqrt(
            (p.X-prevPt.X)*(p.X-prevPt.X) + (p.Y-prevPt.Y)*(p.Y-prevPt.Y)));
        prevPt = p;
    }
    Check(maxStep <= 1.6, "live curve steps small, no polygon facets");
    Check(Math.Abs(seg[^1].X - 43) < 0.01 && Math.Abs(seg[^1].Y - 15) < 0.01,
          "segment ends exactly at midpoint(b,c) for seamless join");
    // Curve bows toward control point, not straight chord.
    Check(seg.Any(p => p.X > 20 && p.X < 32 && p.Y < p.X * 15.0 / 43 - 1),
          "live segment is a curve, not a straight quad");

    // Sharp corner preserved: right angle stays a corner.
    var corner = InkSmoothing.SmoothLive(new List<InkPoint>
        { new(0,0,.5), new(40,0,.5), new(40,40,.5) });
    Check(corner.Any(p => Math.Abs(p.X-40) < 0.01 && Math.Abs(p.Y) < 0.01),
          "sharp corner point preserved in live smoothing");
    Check(InkSmoothing.IsSharpCorner(
              new InkPoint(0,0), new InkPoint(40,0), new InkPoint(40,40)),
          "right angle detected as corner");
    Check(!InkSmoothing.IsSharpCorner(
              new InkPoint(0,0), new InkPoint(40,2), new InkPoint(80,0)),
          "gentle curve not a corner");
    Check(!InkSmoothing.IsSharpCorner(
              new InkPoint(0,0), new InkPoint(1,0), new InkPoint(1,1)),
          "tiny jitter not a corner");

    // Committed smoothing also keeps the corner.
    var committed = InkSmoothing.Smooth(new List<InkPoint>
        { new(0,0,.5), new(20,0,.5), new(40,0,.5),
          new(40,20,.5), new(40,40,.5) });
    Check(committed.Any(p => Math.Abs(p.X-40) < 1.5 && Math.Abs(p.Y) < 1.5),
          "committed smoothing preserves intentional corner");

    // Tip samples: smooth curve through remaining + prediction.
    var tip = InkSmoothing.LiveTipSamples(
        new InkPoint(0,0,.5),
        new List<InkPoint> { new(25,4,.5) },
        new InkPoint(42,12,.5));
    Check(tip.Count >= 25, "tip interpolated to ~1pt steps");
    Check(Math.Abs(tip[^1].X-42) < 0.01, "tip reaches predicted point");
    // SmoothLive endpoints exact.
    var live = InkSmoothing.SmoothLive(new List<InkPoint>
        { new(0,0,.5), new(30,10,.5), new(55,30,.5) });
    Check(live[0].X == 0 && Math.Abs(live[^1].X-55) < 0.01
          && Math.Abs(live[^1].Y-30) < 0.01,
          "SmoothLive endpoints exact");
}

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILURES");
return failures == 0 ? 0 : 1;
