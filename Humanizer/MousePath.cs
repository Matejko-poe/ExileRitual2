using System;
using System.Collections.Generic;
using System.Numerics;

namespace Humanizer;

// windmouse path model adapted from benland100's windmouse algorithm (public human-mouse model).
// sychotix's inputhumanizer (github.com/sychotixdev/InputHumanizer) was studied for inspiration only,
// none of its code is used and it is not a dependency. this is our own implementation.

// one cursor sample plus how long to wait before moving to the next.
public readonly record struct Waypoint(Vector2 Point, int DelayMs);

// plain tuning knobs. defaults are sane; a host plugin can build its own from settings.
public sealed class HumanizerConfig
{
    // windmouse
    public float Gravity = 9f;         // pull toward the target. floored against MaxStep, see WindMouse
    public float Wind = 3f;
    public float MaxStep = 15f;        // bigger step = fewer waypoints = snappier move
    public float SlowDistance = 8f;    // inside this radius, switch to fine-control velocity (shorter crawl tail)

    // per-step move timing (ms). total move time emerges from step count, so far = longer.
    // note: coroutine yields advance per game-frame, so delays below frame time mostly floor out.
    public int StepDelayMin = 4;
    public int StepDelayMax = 9;

    // click timing (ms). executor uses these, not the path.
    public int PreClickSettleMin = 20, PreClickSettleMax = 60;
    public int ClickDwellMin = 40, ClickDwellMax = 90;
    public int PostClickSettleMin = 30, PostClickSettleMax = 90;
    public int ReactionMin = 90, ReactionMax = 220;
}

public static class MousePath
{
    static readonly float Sqrt3 = MathF.Sqrt(3f);
    static readonly float Sqrt5 = MathF.Sqrt(5f);

    // minimum gravity per unit of MaxStep, below which the path stops converging (see WindMouse)
    const float GravityPerMaxStep = 0.6f;

    // absolute-screen-space waypoints from -> to. deterministic for a given rng.
    // no overshoot - precision matters more than looking human here, so we walk straight to the target.
    // the aim-past-then-settle-back that windmouse normally does reads as the cursor rubberbanding, and
    // a search result or a small amount field is easy to miss on the way back.
    public static IReadOnlyList<Waypoint> Generate(Vector2 from, Vector2 to, HumanizerConfig cfg, Random rng)
    {
        var pts = new List<Waypoint>();
        WindMouse(from, to, cfg, rng, pts);

        // always finish dead on target (windmouse stops within ~1px)
        pts.Add(new Waypoint(to, StepDelay(cfg, rng)));
        return pts;
    }

    static void WindMouse(Vector2 start, Vector2 end, HumanizerConfig cfg, Random rng, List<Waypoint> outPts)
    {
        float windX = 0f, windY = 0f, veloX = 0f, veloY = 0f;
        float maxStep = cfg.MaxStep;   // local copy, the else-branch mutates it
        float curX = start.X, curY = start.Y;
        float dist;

        // gravity is the only thing steering the cursor back at the target, and momentum gets to be a
        // whole maxStep per step. let maxStep outrun it and the cursor orbits the target for a dozen
        // laps instead of closing on it - very visible on the Fast preset. 0.6 is where the stock 9/15
        // pairing already sits, so a default config moves exactly as before.
        float gravity = MathF.Max(cfg.Gravity, cfg.MaxStep * GravityPerMaxStep);

        // step budget so a bad host config (gravity/maxstep <= 0) can't spin forever on the render thread.
        // the trailing pts.Add(to) in Generate snaps the endpoint if we bail early.
        int budget = 10_000;
        while ((dist = Dist(curX, curY, end.X, end.Y)) >= 1f && budget-- > 0)
        {
            float w = MathF.Min(cfg.Wind, dist);
            if (dist >= cfg.SlowDistance)
            {
                windX = windX / Sqrt3 + (2f * (float)rng.NextDouble() - 1f) * w / Sqrt5;
                windY = windY / Sqrt3 + (2f * (float)rng.NextDouble() - 1f) * w / Sqrt5;
            }
            else
            {
                windX /= Sqrt3;
                windY /= Sqrt3;
                if (maxStep < 3f) maxStep = (float)rng.NextDouble() * 3f + 3f;
                else maxStep /= Sqrt5;
            }

            veloX += windX + gravity * (end.X - curX) / dist;
            veloY += windY + gravity * (end.Y - curY) / dist;

            // cap the step by what's left, not just maxStep. without this the accumulated velocity sails
            // past the target and rings back, worst on short moves where one step is most of the trip.
            float cap = MathF.Min(maxStep, dist);
            float veloMag = MathF.Sqrt(veloX * veloX + veloY * veloY);
            if (veloMag > cap)
            {
                float randStep = cap / 2f + (float)rng.NextDouble() * cap / 2f;
                veloX = veloX / veloMag * randStep;
                veloY = veloY / veloMag * randStep;
            }

            curX += veloX;
            curY += veloY;
            outPts.Add(new Waypoint(new Vector2(MathF.Round(curX), MathF.Round(curY)), StepDelay(cfg, rng)));
        }
    }

    static int StepDelay(HumanizerConfig cfg, Random rng) => rng.Next(cfg.StepDelayMin, cfg.StepDelayMax + 1);
    static float Dist(float ax, float ay, float bx, float by) => MathF.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
}
