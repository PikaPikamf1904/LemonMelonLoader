using System;

namespace LemonBench.Workload
{
    /// <summary>Parameters shared by every implementation of the workload.</summary>
    public sealed class WorldConfig
    {
        public int Agents;
        public int Seed = 12345;
        public float Density = 0.02f;      // agents per square unit
        public float AgentSpeed = 6f;
        public float SenseRadius = 18f;    // target search radius
        public float FireRange = 14f;
        public float ProjectileSpeed = 40f;
        public float HitRadius = 1.2f;
        public int ProjectileLifeFrames = 30;
        public int FireCooldownFrames = 20;
        public int RetargetInterval = 8;   // each agent re-selects its target every N frames (staggered)
        public int MaxHp = 5;
        public int Damage = 1;
        public float Dt = 1f / 60f;

        public float ArenaSize => MathF.Sqrt(Agents / Density);
        public int ProjectileCapacity => Math.Max(64, Agents / 2);
    }

    /// <summary>
    /// Scalar rules used by every implementation. Keeping the arithmetic here guarantees identical floating-point
    /// expressions, so baseline and optimized runs must produce bit-identical state.
    /// </summary>
    public static class SimMath
    {
        public static void InitialAgent(int seed, int id, float arena, float speed,
            out float x, out float y, out float vx, out float vy, out int team, out int cooldown)
        {
            var h = Hash(seed, id, 0);
            x = Unit(h) * arena;
            y = Unit(Hash(seed, id, 1)) * arena;
            var angle = Unit(Hash(seed, id, 2)) * MathF.PI * 2f;
            vx = MathF.Cos(angle) * speed;
            vy = MathF.Sin(angle) * speed;
            team = id & 1;
            cooldown = (int)(Hash(seed, id, 3) % 20);
        }

        public static void Move(ref float x, ref float y, ref float vx, ref float vy, float dt, float arena)
        {
            x += vx * dt;
            y += vy * dt;
            if (x < 0f) { x = -x; vx = -vx; }
            else if (x > arena) { x = arena - (x - arena); vx = -vx; }
            if (y < 0f) { y = -y; vy = -vy; }
            else if (y > arena) { y = arena - (y - arena); vy = -vy; }
        }

        public static float Dist2(float ax, float ay, float bx, float by)
        {
            var dx = bx - ax;
            var dy = by - ay;
            return (dx * dx) + (dy * dy);
        }

        /// <summary>Nearest wins; equal distance goes to the lower id, so the answer is independent of visit order.</summary>
        public static bool Better(float d2, int id, float bestD2, int bestId)
            => d2 < bestD2 || (d2 == bestD2 && id < bestId);

        public static void Aim(float fromX, float fromY, float toX, float toY, float speed, out float vx, out float vy)
        {
            var dx = toX - fromX;
            var dy = toY - fromY;
            var len = MathF.Sqrt((dx * dx) + (dy * dy));
            if (len < 1e-6f) { vx = speed; vy = 0f; return; }
            var inv = speed / len;
            vx = dx * inv;
            vy = dy * inv;
        }

        public static void Respawn(int seed, int id, int deaths, float arena, out float x, out float y)
        {
            x = Unit(Hash(seed, id, 100 + deaths)) * arena;
            y = Unit(Hash(seed, id, 200 + deaths)) * arena;
        }

        public static uint Hash(int seed, int a, int b)
        {
            unchecked
            {
                var h = (uint)seed * 0x9E3779B1u;
                h ^= (uint)a * 0x85EBCA77u;
                h = (h << 13) | (h >> 19);
                h ^= (uint)b * 0xC2B2AE3Du;
                h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
                return h;
            }
        }

        public static float Unit(uint h) => (h >> 8) * (1f / 16777216f);
    }

    /// <summary>Order-sensitive checksum over the simulation state (FNV-1a over raw bits).</summary>
    public struct StateHash
    {
        private ulong h;
        public static StateHash Create() => new StateHash { h = 14695981039346656037UL };
        public void Add(int v) { unchecked { h ^= (uint)v; h *= 1099511628211UL; } }
        public void Add(float v) => Add(BitConverter.SingleToInt32Bits(v));
        public void Add(long v) { Add((int)v); Add((int)(v >> 32)); }
        public ulong Value => h;
    }

    public interface ISimulation
    {
        string Name { get; }
        void Step(int frame);
        ulong Checksum();
        SimCounters Counters { get; }
    }

    public struct SimCounters
    {
        public long AgentUpdates, TargetQueries, ProjectileUpdates, ProjectilesFired, Hits, Kills, EventsProcessed, DistanceChecks;
        public long Operations => AgentUpdates + TargetQueries + ProjectileUpdates + EventsProcessed;

        public void AddTo(ref StateHash h)
        {
            h.Add(AgentUpdates); h.Add(TargetQueries); h.Add(ProjectileUpdates);
            h.Add(ProjectilesFired); h.Add(Hits); h.Add(Kills); h.Add(EventsProcessed);
        }
    }
}
