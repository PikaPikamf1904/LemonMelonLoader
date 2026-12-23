using System.Collections.Generic;

namespace LemonBench.Workload
{
    /// <summary>
    /// Straightforward implementation in the style of typical unoptimized game/mod code: one class per entity,
    /// brute-force O(n²) queries that return a new List, a new object per projectile and per event.
    /// Same rules and arithmetic as <see cref="OptimizedWorld"/>.
    /// </summary>
    public sealed class BaselineWorld : ISimulation
    {
        private sealed class Agent
        {
            public int Id, Team, Hp, Cooldown, Target, Kills, Deaths;
            public float X, Y, Vx, Vy;
        }

        private sealed class Projectile
        {
            public float X, Y, Vx, Vy;
            public int Team, Owner, Life;
            public bool Dead;
        }

        private abstract class SimEvent { }
        private sealed class DamageEvent : SimEvent { public Agent Target, Source; }
        private sealed class KillEvent : SimEvent { public Agent Victim, Killer; }

        private readonly WorldConfig cfg;
        private readonly float arena;
        private readonly List<Agent> agents = new();
        private readonly List<Projectile> projectiles = new();
        private readonly Queue<SimEvent> events = new();
        private SimCounters counters;

        public BaselineWorld(WorldConfig cfg)
        {
            this.cfg = cfg;
            arena = cfg.ArenaSize;
            for (var i = 0; i < cfg.Agents; i++)
            {
                SimMath.InitialAgent(cfg.Seed, i, arena, cfg.AgentSpeed, out var x, out var y, out var vx, out var vy, out var team, out var cd);
                agents.Add(new Agent { Id = i, Team = team, Hp = cfg.MaxHp, Cooldown = cd, Target = -1, X = x, Y = y, Vx = vx, Vy = vy });
            }
        }

        public string Name => "baseline";
        public SimCounters Counters => counters;

        public void Step(int frame)
        {
            foreach (var a in agents)
            {
                SimMath.Move(ref a.X, ref a.Y, ref a.Vx, ref a.Vy, cfg.Dt, arena);
                counters.AgentUpdates++;
            }

            var sense2 = cfg.SenseRadius * cfg.SenseRadius;
            foreach (var a in agents)
            {
                if ((frame + a.Id) % cfg.RetargetInterval != 0)
                    continue;
                counters.TargetQueries++;
                var enemies = GetEnemiesInRange(a.X, a.Y, a.Team, sense2);
                Agent best = null;
                var bestD2 = float.MaxValue;
                foreach (var e in enemies)
                {
                    var d2 = SimMath.Dist2(a.X, a.Y, e.X, e.Y);
                    if (best == null || SimMath.Better(d2, e.Id, bestD2, best.Id))
                    {
                        best = e;
                        bestD2 = d2;
                    }
                }
                a.Target = best?.Id ?? -1;
            }

            var fire2 = cfg.FireRange * cfg.FireRange;
            foreach (var a in agents)
            {
                a.Cooldown--;
                if (a.Cooldown > 0 || a.Target < 0 || projectiles.Count >= cfg.ProjectileCapacity)
                    continue;
                var t = agents[a.Target];
                if (SimMath.Dist2(a.X, a.Y, t.X, t.Y) > fire2)
                    continue;
                SimMath.Aim(a.X, a.Y, t.X, t.Y, cfg.ProjectileSpeed, out var vx, out var vy);
                projectiles.Add(new Projectile { X = a.X, Y = a.Y, Vx = vx, Vy = vy, Team = a.Team, Owner = a.Id, Life = cfg.ProjectileLifeFrames });
                a.Cooldown = cfg.FireCooldownFrames;
                counters.ProjectilesFired++;
            }

            var hit2 = cfg.HitRadius * cfg.HitRadius;
            foreach (var p in projectiles)
            {
                p.X += p.Vx * cfg.Dt;
                p.Y += p.Vy * cfg.Dt;
                p.Life--;
                counters.ProjectileUpdates++;

                var candidates = GetEnemiesInRange(p.X, p.Y, p.Team, hit2);
                Agent best = null;
                var bestD2 = float.MaxValue;
                foreach (var e in candidates)
                {
                    var d2 = SimMath.Dist2(p.X, p.Y, e.X, e.Y);
                    if (best == null || SimMath.Better(d2, e.Id, bestD2, best.Id))
                    {
                        best = e;
                        bestD2 = d2;
                    }
                }
                if (best != null)
                {
                    events.Enqueue(new DamageEvent { Target = best, Source = agents[p.Owner] });
                    counters.Hits++;
                    p.Dead = true;
                }
                else if (p.Life <= 0)
                    p.Dead = true;
            }
            projectiles.RemoveAll(p => p.Dead);

            while (events.Count > 0)
            {
                var ev = events.Dequeue();
                counters.EventsProcessed++;
                if (ev is DamageEvent d)
                {
                    d.Target.Hp -= cfg.Damage;
                    if (d.Target.Hp <= 0)
                        events.Enqueue(new KillEvent { Victim = d.Target, Killer = d.Source });
                }
                else if (ev is KillEvent k)
                {
                    k.Killer.Kills++;
                    k.Victim.Deaths++;
                    k.Victim.Hp = cfg.MaxHp;
                    SimMath.Respawn(cfg.Seed, k.Victim.Id, k.Victim.Deaths, arena, out k.Victim.X, out k.Victim.Y);
                    counters.Kills++;
                }
            }
        }

        private List<Agent> GetEnemiesInRange(float x, float y, int team, float r2)
        {
            var result = new List<Agent>();
            foreach (var e in agents)
            {
                counters.DistanceChecks++;
                if (e.Team != team && SimMath.Dist2(x, y, e.X, e.Y) <= r2)
                    result.Add(e);
            }
            return result;
        }

        public ulong Checksum()
        {
            var h = StateHash.Create();
            foreach (var a in agents)
            {
                h.Add(a.X); h.Add(a.Y); h.Add(a.Vx); h.Add(a.Vy);
                h.Add(a.Hp); h.Add(a.Cooldown); h.Add(a.Target); h.Add(a.Kills); h.Add(a.Deaths);
            }
            h.Add(projectiles.Count);
            foreach (var p in projectiles)
            {
                h.Add(p.X); h.Add(p.Y); h.Add(p.Owner); h.Add(p.Life);
            }
            counters.AddTo(ref h);
            return h.Value;
        }
    }
}
