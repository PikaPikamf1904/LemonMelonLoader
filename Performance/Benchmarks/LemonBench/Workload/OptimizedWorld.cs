using System;
using System.Threading.Tasks;
using MelonLoader.Performance.Simulation;

namespace LemonBench.Workload
{
    /// <summary>
    /// Same rules as <see cref="BaselineWorld"/>, using MelonLoader.Performance utilities: struct-of-arrays state,
    /// one <see cref="UniformGrid2D"/> per team rebuilt each frame, struct visitors, stably compacted projectile
    /// arrays and a <see cref="RingQueue{T}"/> of struct events. Steady-state frames do not allocate (except the
    /// optional Parallel.For path).
    /// </summary>
    public sealed class OptimizedWorld : ISimulation
    {
        private struct SimEvent
        {
            public byte Kind; // 0 = damage, 1 = kill
            public int Target, Source;
        }

        private readonly WorldConfig cfg;
        private readonly float arena;
        private readonly bool parallelTargeting;
        private readonly int n;

        private readonly float[] x, y, vx, vy;
        private readonly int[] team, hp, cooldown, target, kills, deaths;

        // Per-team grid inputs: positions and the agent id for each team-local slot.
        private readonly UniformGrid2D[] grids = new UniformGrid2D[2];
        private readonly float[][] teamX = new float[2][], teamY = new float[2][];
        private readonly int[][] teamIds = new int[2][];
        private readonly int[] teamCount = new int[2];

        private readonly float[] px, py, pvx, pvy;
        private readonly int[] pteam, powner, plife;
        private int pcount;

        private readonly RingQueue<SimEvent> events = new(1024);
        private SimCounters counters;

        public OptimizedWorld(WorldConfig cfg, bool parallelTargeting = false)
        {
            this.cfg = cfg;
            this.parallelTargeting = parallelTargeting;
            arena = cfg.ArenaSize;
            n = cfg.Agents;
            x = new float[n]; y = new float[n]; vx = new float[n]; vy = new float[n];
            team = new int[n]; hp = new int[n]; cooldown = new int[n]; target = new int[n]; kills = new int[n]; deaths = new int[n];
            for (var i = 0; i < n; i++)
            {
                SimMath.InitialAgent(cfg.Seed, i, arena, cfg.AgentSpeed, out x[i], out y[i], out vx[i], out vy[i], out team[i], out cooldown[i]);
                hp[i] = cfg.MaxHp;
                target[i] = -1;
            }

            // Cell size trades query cost for the two radii in use (sense 18, hit 1.2).
            var cell = Math.Max(cfg.HitRadius * 4f, cfg.SenseRadius / 3f);
            for (var t = 0; t < 2; t++)
            {
                grids[t] = new UniformGrid2D(0, 0, Math.Max(arena, 1f), Math.Max(arena, 1f), cell);
                teamX[t] = new float[n];
                teamY[t] = new float[n];
                teamIds[t] = new int[n];
            }

            var cap = cfg.ProjectileCapacity;
            px = new float[cap]; py = new float[cap]; pvx = new float[cap]; pvy = new float[cap];
            pteam = new int[cap]; powner = new int[cap]; plife = new int[cap];
        }

        public string Name => parallelTargeting ? "optimized-mt" : "optimized";
        public SimCounters Counters => counters;

        private struct NearestVisitor : IGridVisitor
        {
            public int[] Ids;
            public float BestD2;
            public int BestId;
            public int Checks;

            public bool Visit(int slot, float d2)
            {
                // The grid computes d2 as (px - qx)^2 + (py - qy)^2, the same expression as SimMath.Dist2,
                // so comparisons match the baseline bit for bit.
                Checks++;
                var id = Ids[slot];
                if (BestId < 0 || SimMath.Better(d2, id, BestD2, BestId))
                {
                    BestD2 = d2;
                    BestId = id;
                }
                return true;
            }
        }

        public void Step(int frame)
        {
            for (var i = 0; i < n; i++)
                SimMath.Move(ref x[i], ref y[i], ref vx[i], ref vy[i], cfg.Dt, arena);
            counters.AgentUpdates += n;

            BuildGrids();

            // The parallel path lives in its own method: a lambda capturing 'frame' here would make the compiler
            // allocate its closure on every Step call, even when the serial branch runs.
            counters.TargetQueries += parallelTargeting ? SelectTargetsParallel(frame) : SelectTargets(frame, 0, n);

            var fire2 = cfg.FireRange * cfg.FireRange;
            var cap = cfg.ProjectileCapacity;
            for (var i = 0; i < n; i++)
            {
                cooldown[i]--;
                var t = target[i];
                if (cooldown[i] > 0 || t < 0 || pcount >= cap)
                    continue;
                if (SimMath.Dist2(x[i], y[i], x[t], y[t]) > fire2)
                    continue;
                SimMath.Aim(x[i], y[i], x[t], y[t], cfg.ProjectileSpeed, out var avx, out var avy);
                var s = pcount++;
                px[s] = x[i]; py[s] = y[i]; pvx[s] = avx; pvy[s] = avy;
                pteam[s] = team[i]; powner[s] = i; plife[s] = cfg.ProjectileLifeFrames;
                cooldown[i] = cfg.FireCooldownFrames;
                counters.ProjectilesFired++;
            }

            var write = 0;
            for (var s = 0; s < pcount; s++)
            {
                px[s] += pvx[s] * cfg.Dt;
                py[s] += pvy[s] * cfg.Dt;
                plife[s]--;
                counters.ProjectileUpdates++;

                var enemy = 1 - pteam[s];
                var v = new NearestVisitor { Ids = teamIds[enemy], BestId = -1, BestD2 = float.MaxValue };
                grids[enemy].Query(px[s], py[s], cfg.HitRadius, ref v);
                counters.DistanceChecks += v.Checks;

                var dead = false;
                if (v.BestId >= 0)
                {
                    events.Enqueue(new SimEvent { Kind = 0, Target = v.BestId, Source = powner[s] });
                    counters.Hits++;
                    dead = true;
                }
                else if (plife[s] <= 0)
                    dead = true;

                if (!dead)
                {
                    // Stable compaction keeps creation order, matching the baseline's RemoveAll.
                    if (write != s)
                    {
                        px[write] = px[s]; py[write] = py[s]; pvx[write] = pvx[s]; pvy[write] = pvy[s];
                        pteam[write] = pteam[s]; powner[write] = powner[s]; plife[write] = plife[s];
                    }
                    write++;
                }
            }
            pcount = write;

            while (events.TryDequeue(out var ev))
            {
                counters.EventsProcessed++;
                if (ev.Kind == 0)
                {
                    hp[ev.Target] -= cfg.Damage;
                    if (hp[ev.Target] <= 0)
                        events.Enqueue(new SimEvent { Kind = 1, Target = ev.Target, Source = ev.Source });
                }
                else
                {
                    kills[ev.Source]++;
                    deaths[ev.Target]++;
                    hp[ev.Target] = cfg.MaxHp;
                    SimMath.Respawn(cfg.Seed, ev.Target, deaths[ev.Target], arena, out x[ev.Target], out y[ev.Target]);
                    counters.Kills++;
                }
            }
        }

        private long SelectTargetsParallel(int frame)
        {
            const int chunk = 1024;
            var chunks = (n + chunk - 1) / chunk;
            long queries = 0;
            Parallel.For(0, chunks, c =>
            {
                var q = SelectTargets(frame, c * chunk, Math.Min(n, (c + 1) * chunk));
                System.Threading.Interlocked.Add(ref queries, q);
            });
            return queries;
        }

        private void BuildGrids()
        {
            teamCount[0] = teamCount[1] = 0;
            for (var i = 0; i < n; i++)
            {
                var t = team[i];
                var k = teamCount[t]++;
                teamX[t][k] = x[i];
                teamY[t][k] = y[i];
                teamIds[t][k] = i;
            }
            grids[0].Build(teamX[0], teamY[0], teamCount[0]);
            grids[1].Build(teamX[1], teamY[1], teamCount[1]);
        }

        private long SelectTargets(int frame, int from, int to)
        {
            long queries = 0, checks = 0;
            for (var i = from; i < to; i++)
            {
                if ((frame + i) % cfg.RetargetInterval != 0)
                    continue;
                queries++;
                var enemy = 1 - team[i];
                var v = new NearestVisitor { Ids = teamIds[enemy], BestId = -1, BestD2 = float.MaxValue };
                grids[enemy].Query(x[i], y[i], cfg.SenseRadius, ref v);
                target[i] = v.BestId;
                checks += v.Checks;
            }
            if (!parallelTargeting)
                counters.DistanceChecks += checks;
            return queries;
        }

        public ulong Checksum()
        {
            var h = StateHash.Create();
            for (var i = 0; i < n; i++)
            {
                h.Add(x[i]); h.Add(y[i]); h.Add(vx[i]); h.Add(vy[i]);
                h.Add(hp[i]); h.Add(cooldown[i]); h.Add(target[i]); h.Add(kills[i]); h.Add(deaths[i]);
            }
            h.Add(pcount);
            for (var s = 0; s < pcount; s++)
            {
                h.Add(px[s]); h.Add(py[s]); h.Add(powner[s]); h.Add(plife[s]);
            }
            counters.AddTo(ref h);
            return h.Value;
        }
    }
}
