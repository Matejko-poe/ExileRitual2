using System;
using System.Numerics;
using System.Windows.Forms;
using ExileCore2;
using ExileCore2.Shared;

namespace Humanizer;

// game-facing executor. walks MousePath waypoints via Input + frame waits.
// PoE2 has no coroutine runner, so every step is a SyncTask the caller awaits directly -
// no manual MoveNext draining like the PoE1 copy needed.
public sealed class HumanInput
{
    readonly HumanizerConfig _cfg;
    readonly Random _rng;

    public HumanInput(HumanizerConfig cfg, Random rng)
    {
        _cfg = cfg ?? new HumanizerConfig();
        _rng = rng ?? new Random();
    }

    // frame-driven sleep, the replacement for PoE1's WaitTime yield.
    public static async SyncTask<bool> Wait(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) await TaskUtils.NextFrame();
        return true;
    }

    // move only. targets are absolute screen coords (same space Input.SetCursorPos writes and
    // callers already build from GetClientRect). read the start from the os in that same absolute
    // space - Input.MousePosition is game-window-relative and would teleport the path to the
    // wrong monitor. Cursor.Position is the winapi absolute cursor, no game-window offset math.
    public async SyncTask<bool> MoveTo(Vector2 target)
    {
        var cur = Cursor.Position;
        var from = new Vector2(cur.X, cur.Y);
        foreach (var wp in MousePath.Generate(from, target, _cfg, _rng))
        {
            Input.SetCursorPos(wp.Point);
            await Wait(wp.DelayMs);
        }
        return true;
    }

    // press-dwell-release at the current position.
    public async SyncTask<bool> Click(MouseButtons button = MouseButtons.Left)
    {
        await Wait(Range(_cfg.PreClickSettleMin, _cfg.PreClickSettleMax));

        // finally, not a plain Up - an abort mid-dwell must not leave the button held
        try
        {
            Down(button);
            await Wait(Range(_cfg.ClickDwellMin, _cfg.ClickDwellMax));
        }
        finally
        {
            Up(button);
        }

        await Wait(Range(_cfg.PostClickSettleMin, _cfg.PostClickSettleMax));
        return true;
    }

    // the one-liner clickers use: move there, then click.
    public async SyncTask<bool> ClickAt(Vector2 target, MouseButtons button = MouseButtons.Left)
    {
        await MoveTo(target);
        await Click(button);
        return true;
    }

    // press-dwell-release one key, humanized. jittered dwell then a short between-key gap.
    public async SyncTask<bool> PressKey(Keys key)
    {
        Input.KeyDown(key);
        await Wait(Range(_cfg.ClickDwellMin, _cfg.ClickDwellMax));
        Input.KeyUp(key);
        await Wait(Range(_cfg.ReactionMin, _cfg.ReactionMax) / 3);
        return true;
    }

    // ctrl+<key>. the chord itself is one atomic SendInput batch (see NativeInput) - driving it as
    // separate Input.KeyDown/KeyUp calls spreads it over frames and the client sees a bare key.
    // humanized delay stays either side, which is where the timing variance actually reads anyway.
    // false means the batch never went through; the caller decides how loud to be about it.
    public async SyncTask<bool> PressWithControl(Keys key)
    {
        await Wait(Range(_cfg.PreClickSettleMin, _cfg.PreClickSettleMax));
        var sent = NativeInput.ControlChord((ushort)key);
        await Wait(Range(_cfg.PostClickSettleMin, _cfg.PostClickSettleMax));
        return sent;
    }

    // jittered idle between actions.
    public async SyncTask<bool> ReactionDelay()
    {
        await Wait(Range(_cfg.ReactionMin, _cfg.ReactionMax));
        return true;
    }

    int Range(int min, int max) => _rng.Next(min, max + 1);

    // only left/right supported; anything else falls through to left.
    static void Down(MouseButtons b) { if (b == MouseButtons.Right) Input.RightDown(); else Input.LeftDown(); }
    static void Up(MouseButtons b) { if (b == MouseButtons.Right) Input.RightUp(); else Input.LeftUp(); }
}
