using System;

namespace DeskPip
{
    enum Act { Idle, Walk, Moonwalk, Dash, Hop, Backflip, Spin, Dance, Wave, Look, Sleep, Wake, Teleport, TeleportOut, Happy, Drag, Fall }

    // Pip's behaviour. Pure logic, no Windows calls: the window asks it for a pose each tick.
    // Idle/sleep tick every 200 ms (near-zero CPU); tricks tick at 30 fps only while they play.
    sealed class Brain
    {
        public readonly Pose P = new Pose();
        public float X;                 // window left edge (screen px)
        public float LaneL, LaneR;      // allowed range for X
        public float S = 2f;            // size of one sprite pixel
        public float Headroom = 10f;    // how high Pip may jump without leaving the taskbar
        public bool Wander = true, Hovered, Frozen, Gone, Focus, Listening, Thinking;
        public float CursorDX;
        public Act Current { get { return act; } }

        Act act = Act.Idle;
        int t, count, idleMs = 2500, blinkMs = 3000, microMs = 4000, micro, microLeft, eyeHoldMs, tick;
        float targetX, vx, vy, dragV, fallY;
        bool greet;
        EyeMode heldEyes;
        readonly Random rnd = new Random();

        public int Interval { get { return (act == Act.Idle && !Listening && !Thinking || act == Act.Sleep) ? 200 : (act == Act.Idle ? 90 : 33); } }

        bool Moving { get { return act == Act.Walk || act == Act.Moonwalk || act == Act.Dash || act == Act.Hop; } }

        // ---------------------------------------------------------------- events from the window
        public void Greet() { greet = true; Go(Act.Teleport); t = 12; Shrink(0f); }

        public void OnHover(bool on, float dx)
        {
            Hovered = on;
            CursorDX = dx;
            if (!on) return;
            if (act == Act.Sleep) { Go(Act.Wake); return; }
            if (Moving) { P.Facing = dx >= 0 ? 1 : -1; ToIdle(Span()); }
        }

        public void OnClick()
        {
            if (act == Act.Sleep) { Go(Act.Wake); return; }
            if (act == Act.Drag || act == Act.Fall || act == Act.TeleportOut) return;
            Go(Act.Happy);
        }

        public void DoTrick()
        {
            Act[] tricks = { Act.Backflip, Act.Spin, Act.Dance, Act.Wave, Act.Teleport };
            Start(tricks[rnd.Next(tricks.Length)]);
        }

        // Stop wandering right now (used when you start talking to Pip).
        public void Hold()
        {
            if (Moving || act == Act.Sleep || act == Act.Dance || act == Act.Spin) ToIdle(Span());
        }

        // Play a specific animation now (used for reminders and celebrations).
        public void Perform(Act a)
        {
            if (act == Act.Drag || act == Act.Fall || act == Act.TeleportOut || act == Act.Teleport) return;
            if (act == Act.Sleep) { Go(Act.Wake); return; }
            Start(a);
        }

        public void StartDrag() { Go(Act.Drag); dragV = 0; }
        public void DragTo(float x) { dragV = x - X; X = Clamp(x); }
        public void Drop() { if (act == Act.Drag) { Go(Act.Fall); vy = 0; fallY = Headroom * 0.7f; P.JumpY = fallY; } }
        public void Leave() { Go(Act.TeleportOut); }

        // ---------------------------------------------------------------- main tick
        public void Tick()
        {
            tick++;
            if (act != Act.Idle) Base();
            switch (act)
            {
                case Act.Idle: Idle(); break;
                case Act.Walk: Walk(); break;
                case Act.Moonwalk: Moonwalk(); break;
                case Act.Dash: Dash(); break;
                case Act.Hop: Hop(); break;
                case Act.Backflip: Backflip(); break;
                case Act.Spin: Spin(); break;
                case Act.Dance: Dance(); break;
                case Act.Wave: Wave(); break;
                case Act.Look: LookAround(); break;
                case Act.Sleep: Sleep(); break;
                case Act.Wake: Wake(); break;
                case Act.Teleport: Teleport(false); break;
                case Act.TeleportOut: Teleport(true); break;
                case Act.Happy: Happy(); break;
                case Act.Drag: Drag(); break;
                case Act.Fall: Fall(); break;
            }
            X = Clamp(X);
            t++;
        }

        // ---------------------------------------------------------------- helpers
        float Clamp(float x) { return Math.Max(LaneL, Math.Min(LaneR, x)); }
        int Span() { return rnd.Next(20000, 40001); }

        void Base()
        {
            P.JumpY = 0; P.Rot = 0; P.JitterX = 0; P.SX = 1; P.SY = 1;
            P.ArmL = 0; P.ArmR = 0; P.Antenna = 0; P.Look = 0;
            P.Eyes = EyeMode.Open; P.LiftL = false; P.LiftR = false;
            P.SpeedLines = false; P.Zzz = -1; P.Sparkle = -1; P.Bulb = Palette.Bulb;
        }

        void Go(Act a) { act = a; t = 0; Base(); }
        void ToIdle(int ms) { Go(Act.Idle); idleMs = ms; }
        void AfterGlow(EyeMode e, int ms) { heldEyes = e; eyeHoldMs = ms; }
        float Arc(float p) { return 4f * p * (1f - p); }

        float PickTarget(float minDist, float maxDist)
        {
            float span = LaneR - LaneL;
            if (span < 4) return X;
            for (int i = 0; i < 6; i++)
            {
                float d = minDist + (float)rnd.NextDouble() * (maxDist - minDist);
                float tx = X + (rnd.Next(2) == 0 ? -d : d);
                if (tx >= LaneL && tx <= LaneR) return tx;
            }
            return LaneL + (float)rnd.NextDouble() * span;
        }

        void PickNext()
        {
            // weights tuned for "balanced": mostly calm strolls, a trick now and then
            Act[] moving = { Act.Walk, Act.Walk, Act.Walk, Act.Hop, Act.Dash, Act.Moonwalk, Act.Teleport };
            Act[] still = { Act.Backflip, Act.Spin, Act.Dance, Act.Wave, Act.Look, Act.Look, Act.Sleep };
            Act next;
            if (Wander && rnd.Next(100) < 55) next = moving[rnd.Next(moving.Length)];
            else next = still[rnd.Next(still.Length)];
            Start(next);
        }

        void Start(Act a)
        {
            Go(a);
            switch (a)
            {
                case Act.Walk: targetX = PickTarget(120, 520); break;
                case Act.Moonwalk: targetX = PickTarget(70, 200); break;
                case Act.Dash: targetX = PickTarget(320, 1400); vx = 0; break;
                case Act.Hop: count = rnd.Next(3, 6); targetX = X; P.Facing = rnd.Next(2) == 0 ? -1 : 1; break;
                case Act.Sleep: count = rnd.Next(50, 100); break;   // 10–20 s at 5 fps
            }
        }

        // ---------------------------------------------------------------- behaviours
        void Idle()
        {
            Base();
            const int dt = 200;
            if (!Hovered && !Frozen && !Focus && !Listening && !Thinking) idleMs -= dt;
            blinkMs -= dt;
            microMs -= dt;

            if (Listening)
            {
                P.Eyes = EyeMode.Wide;
                P.Look = 0;
                P.Bulb = (tick / 2) % 2 == 0 ? Palette.BulbFlash : Palette.Bulb;
                P.Antenna = (tick / 3) % 2 == 0 ? 1 : -1;
                P.SY = (tick / 4) % 2 == 0 ? 1f : 0.96f;
                return;
            }
            if (Thinking)
            {
                P.Look = (tick / 4) % 2 == 0 ? -1 : 1;
                P.Eyes = EyeMode.Open;
                P.Bulb = Palette.Hue(tick * 25f);
                return;
            }
            if (Hovered)
            {
                P.Look = (CursorDX >= 0 ? 1 : -1) * P.Facing;
                P.Eyes = EyeMode.Happy;
                P.Antenna = (tick / 2) % 2 == 0 ? 1 : -1;
                return;
            }
            if (Frozen) { P.Eyes = EyeMode.Happy; P.ArmR = 1; return; }

            if (eyeHoldMs > 0) { eyeHoldMs -= dt; P.Eyes = heldEyes; }
            else if (blinkMs <= 0) { P.Eyes = EyeMode.Blink; blinkMs = rnd.Next(2500, 6000); }

            if (microMs <= 0) { microMs = rnd.Next(3000, 7000); micro = rnd.Next(4); microLeft = rnd.Next(3, 7); }
            if (microLeft > 0)
            {
                microLeft--;
                switch (micro)
                {
                    case 0: P.Look = microLeft > 2 ? -1 : 1; break;
                    case 1: P.Antenna = microLeft % 2 == 0 ? 1 : -1; break;
                    case 2: P.Bulb = microLeft % 2 == 0 ? Palette.BulbFlash : Palette.Bulb; break;
                    case 3: P.Look = 1; P.SY = microLeft % 2 == 0 ? 0.94f : 1f; break;
                }
            }

            if (idleMs <= 0) PickNext();
        }

        void Walk()
        {
            float dir = Math.Sign(targetX - X);
            if (dir != 0) P.Facing = dir > 0 ? 1 : -1;
            float v = 0.55f * S;
            X += dir * v;
            bool step = (t / 6) % 2 == 0;
            P.LiftL = step; P.LiftR = !step;
            P.JumpY = step ? 0 : S * 0.5f;
            P.Look = 1;
            P.Eyes = t % 90 > 84 ? EyeMode.Blink : EyeMode.Open;
            if (Math.Abs(targetX - X) <= v) { X = targetX; ToIdle(Span()); }
        }

        void Moonwalk()
        {
            float dir = Math.Sign(targetX - X);
            P.Facing = dir > 0 ? -1 : 1;              // faces away from where it's going
            float v = 0.4f * S;
            X += dir * v;
            bool step = (t / 8) % 2 == 0;
            P.LiftL = step; P.LiftR = !step;
            P.Rot = -3f * P.Facing;
            P.Look = -1;
            P.Eyes = EyeMode.Happy;
            P.ArmL = 2;
            if (Math.Abs(targetX - X) <= v) { X = targetX; ToIdle(Span()); AfterGlow(EyeMode.Happy, 1200); }
        }

        void Dash()
        {
            float dir = Math.Sign(targetX - X);
            if (t < 10)                                   // wind-up crouch
            {
                if (dir != 0) P.Facing = dir > 0 ? 1 : -1;
                P.SY = 0.82f; P.SX = 1.12f; P.Look = 1;
                P.Eyes = t < 5 ? EyeMode.Wide : EyeMode.Open;
                return;
            }
            float remaining = Math.Abs(targetX - X);
            if (count == 0)                               // running
            {
                vx = Math.Min(3.4f * S, vx + 0.5f * S);
                X += dir * vx;
                P.SpeedLines = true; P.SpeedPhase = t;
                bool step = (t / 2) % 2 == 0;
                P.LiftL = step; P.LiftR = !step;
                P.Rot = 9f * P.Facing; P.Look = 1; P.ArmL = 2;
                if (remaining < 26 * S) count = 1;
            }
            else                                          // skid to a stop
            {
                vx *= 0.82f;
                X += dir * vx;
                P.Rot = -9f * P.Facing; P.ArmL = 2; P.ArmR = 2; P.Eyes = EyeMode.Wide;
                P.SpeedLines = vx > S; P.SpeedPhase = t;
                if (vx < 0.3f || dir == 0) { count = 0; ToIdle(Span()); AfterGlow(EyeMode.Happy, 1400); }
            }
        }

        void Hop()
        {
            int f = t % 20;
            if (f == 0 && t > 0) count--;
            if (count <= 0) { ToIdle(Span()); return; }
            if (f == 0 && Wander)
            {
                float next = X + P.Facing * 14.4f * S;
                if (next < LaneL || next > LaneR) P.Facing = -P.Facing;
            }
            P.Look = 1;
            if (f < 4) { P.SY = 0.85f; P.SX = 1.1f; P.JumpY = 0; }
            else if (f < 16)
            {
                float p = (f - 4) / 12f;
                P.JumpY = Headroom * 0.8f * Arc(p);
                P.SY = 1.08f; P.SX = 0.94f; P.LiftL = P.LiftR = true; P.ArmL = P.ArmR = 1;
                if (Wander) X += P.Facing * S * 1.2f;
            }
            else { P.SY = 0.88f; P.SX = 1.1f; P.JumpY = 0; }
            P.Eyes = EyeMode.Happy;
        }

        void Backflip()
        {
            if (t < 8) { P.SY = 0.78f; P.SX = 1.15f; P.Eyes = EyeMode.Closed; return; }
            if (t < 32)
            {
                float p = (t - 8) / 24f;
                P.JumpY = Headroom * Arc(p);
                P.Rot = -360f * p * P.Facing;
                P.LiftL = P.LiftR = true; P.Eyes = EyeMode.Wide;
                if (Wander) X -= P.Facing * 0.35f * S;
                return;
            }
            if (t < 38) { P.SY = 0.8f; P.SX = 1.15f; P.Eyes = EyeMode.Happy; return; }
            if (t < 64) { P.ArmL = P.ArmR = 1; P.Eyes = EyeMode.Happy; P.Bulb = Palette.BulbFlash; return; }  // ta-da!
            ToIdle(Span());
        }

        void Spin()
        {
            if (t < 44)
            {
                float p = t / 44f;
                P.SX = (float)Math.Cos(p * Math.PI * 4);
                P.JumpY = Headroom * 0.45f * (float)Math.Sin(p * Math.PI);
                P.ArmL = P.ArmR = 2; P.Eyes = EyeMode.Happy; P.Antenna = (t / 3) % 2 == 0 ? 1 : -1;
                return;
            }
            if (t < 56) { P.SY = 0.88f; P.SX = 1.08f; P.Eyes = EyeMode.Happy; return; }
            ToIdle(Span());
        }

        void Dance()
        {
            if (t >= 128) { ToIdle(Span()); AfterGlow(EyeMode.Happy, 1500); return; }
            P.JumpY = Headroom * 0.35f * Math.Abs((float)Math.Sin(t * Math.PI / 8));
            P.Rot = 11f * (float)Math.Sin(t * Math.PI / 16);
            bool beat = (t / 8) % 2 == 0;
            P.ArmL = beat ? 1 : 0; P.ArmR = beat ? 0 : 1;
            P.LiftL = beat; P.LiftR = !beat;
            P.Eyes = EyeMode.Happy;
            P.Bulb = Palette.Hue(t * 9f);
            P.Antenna = beat ? 1 : -1;
            if (t % 32 == 31) P.Facing = -P.Facing;
        }

        void Wave()
        {
            if (t >= 70) { ToIdle(Span()); return; }
            P.Eyes = EyeMode.Happy;
            P.ArmR = (t / 7) % 2 == 0 ? 1 : 2;
            P.Antenna = (t / 5) % 3 - 1;
            P.Look = 1;
        }

        void LookAround()
        {
            if (t >= 64) { ToIdle(Span()); return; }
            if (t < 18) P.Look = -1;
            else if (t < 36) P.Look = 1;
            else { P.Look = 0; P.Antenna = (t / 4) % 3 - 1; P.Eyes = t < 42 ? EyeMode.Wide : EyeMode.Open; }
            if (t == 18 || t == 19) P.Eyes = EyeMode.Blink;
        }

        void Sleep()   // runs at 5 fps
        {
            P.Eyes = EyeMode.Closed;
            P.Zzz = t % 12;
            P.SY = (t / 5) % 2 == 0 ? 1f : 0.94f;
            P.SX = (t / 5) % 2 == 0 ? 1f : 1.04f;
            P.Bulb = Palette.BulbDim;
            if (t >= count) Go(Act.Wake);
        }

        void Wake()
        {
            if (t < 6) { P.Eyes = EyeMode.Wide; P.Bulb = Palette.BulbFlash; return; }
            if (t < 28) { P.SY = 1.14f; P.SX = 0.9f; P.ArmL = P.ArmR = 1; P.Eyes = EyeMode.Closed; return; }
            if (t < 36) { P.Eyes = (t / 2) % 2 == 0 ? EyeMode.Blink : EyeMode.Open; return; }
            ToIdle(Span());
        }

        void Shrink(float k) { P.SX = k; P.SY = k; }

        void Teleport(bool leaving)
        {
            if (t < 12)
            {
                float p = t / 12f;
                Shrink(1f - p);
                P.Sparkle = p;
                P.JitterX = (float)(rnd.NextDouble() * 2 - 1) * S;
                P.Eyes = EyeMode.Wide;
                return;
            }
            if (leaving) { Shrink(0f); P.Sparkle = -1; Gone = true; return; }
            if (t == 12 && Wander && !greet) X = PickTarget(200, 900);
            if (t < 24)
            {
                float p = (t - 12) / 12f;
                Shrink(p);
                P.Sparkle = 1f - p;
                P.JitterX = (float)(rnd.NextDouble() * 2 - 1) * S * (1f - p);
                P.Eyes = EyeMode.Happy;
                return;
            }
            if (greet) { greet = false; Start(Act.Wave); return; }
            ToIdle(Span());
            AfterGlow(EyeMode.Happy, 1000);
        }

        void Happy()
        {
            if (t >= 18) { ToIdle(Span()); AfterGlow(EyeMode.Happy, 1200); return; }
            float p = t / 18f;
            P.JumpY = Headroom * 0.5f * Arc(p);
            P.ArmL = P.ArmR = 1;
            P.Eyes = EyeMode.Happy;
            P.Bulb = Palette.BulbFlash;
        }

        void Drag()
        {
            P.JumpY = Headroom * 0.7f;
            P.Eyes = EyeMode.Wide;
            P.ArmL = P.ArmR = 1;
            bool kick = (t / 4) % 2 == 0;
            P.LiftL = kick; P.LiftR = !kick;
            float lean = Math.Max(-25f, Math.Min(25f, -dragV * 2.5f));
            P.Rot = lean;
            dragV *= 0.6f;
        }

        void Fall()
        {
            if (fallY > 0)
            {
                vy += 0.35f * S;
                fallY = Math.Max(0, fallY - vy);
                P.JumpY = fallY;
                P.Eyes = EyeMode.Wide; P.ArmL = P.ArmR = 1;
                t = 0;
                return;
            }
            if (t < 6) { P.SY = 0.75f; P.SX = 1.2f; P.Eyes = EyeMode.Closed; return; }
            ToIdle(Span());
            AfterGlow(EyeMode.Happy, 1200);
        }
    }
}
