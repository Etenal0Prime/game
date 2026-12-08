using System.Numerics;

namespace IslandsGame.Core;

public static class BotSystem
{
    public static void SpawnRivalBaseAndBots(WorldState world)
    {
        world.Bots.Clear();
        world.Projectiles.Clear();
        world.LootBags.Clear();

        Island? rival = null;
        foreach (var isl in world.Islands)
        {
            if (isl.OwnerId == 1) { rival = isl; break; }
        }

        if (rival != null)
        {
            // База соперника на занятом острове
            float cx = rival.Center.X + 10.5f;
            float cz = rival.Center.Z - 9.5f;
            float baseY = WorldState.GetOuterIslandHeight(cx, cz, rival) + 0.1f;

            void AddRival(BuildKind kind, BuildTier tier, Vector3 pos, float yaw, float hp)
            {
                world.Structures.Add(new PlacedStructure
                {
                    Kind = kind,
                    Tier = tier,
                    IslandId = rival.Id,
                    OwnerId = 1,
                    Position = pos,
                    Yaw = yaw,
                    Health = hp,
                    MaxHealth = hp,
                    AimYaw = yaw
                });
            }

            AddRival(BuildKind.Foundation, BuildTier.Stone, new Vector3(cx, baseY, cz), 0f, 500f);
            AddRival(BuildKind.Foundation, BuildTier.Wood, new Vector3(cx + 3.6f, baseY, cz), 0f, 250f);
            AddRival(BuildKind.Wall, BuildTier.Stone, new Vector3(cx, baseY + 0.44f, cz - 1.8f), MathF.PI, 500f);
            AddRival(BuildKind.Wall, BuildTier.Wood, new Vector3(cx + 3.6f, baseY + 0.44f, cz - 1.8f), MathF.PI, 250f);
            AddRival(BuildKind.Wall, BuildTier.Wood, new Vector3(cx - 1.8f, baseY + 0.44f, cz), -MathF.PI * 0.5f, 250f);
            AddRival(BuildKind.Wall, BuildTier.Wood, new Vector3(cx + 5.4f, baseY + 0.44f, cz), MathF.PI * 0.5f, 250f);
            AddRival(BuildKind.Wall, BuildTier.Wood, new Vector3(cx, baseY + 0.44f, cz + 1.8f), 0f, 250f);
            AddRival(BuildKind.Doorway, BuildTier.Wood, new Vector3(cx + 3.6f, baseY + 0.44f, cz + 1.8f), 0f, 250f);
            AddRival(BuildKind.Door, BuildTier.Wood, new Vector3(cx + 3.6f, baseY + 0.44f, cz + 1.8f), 0f, 150f);
            AddRival(BuildKind.Ceiling, BuildTier.Wood, new Vector3(cx, baseY + 3.14f, cz), 0f, 250f);
            AddRival(BuildKind.Ceiling, BuildTier.Wood, new Vector3(cx + 3.6f, baseY + 3.14f, cz), 0f, 250f);
            AddRival(BuildKind.Turret, BuildTier.Stone, new Vector3(cx, baseY + 3.38f, cz), rival.Angle + MathF.PI, 500f);

            world.Crates.Add(new LootCrate
            {
                Position = new Vector3(cx + 3.6f, baseY + 0.45f, cz),
                Yaw = 0f,
                IsRivalChest = true
            });

            var guardPos = new Vector3(rival.Center.X - 11f, WorldState.GetOuterIslandHeight(rival.Center.X - 11f, rival.Center.Z + 6f, rival), rival.Center.Z + 6f);
            world.Bots.Add(new BotAgent
            {
                Id = 1,
                HomeIslandId = rival.Id,
                Position = guardPos,
                Health = 100f,
                MaxHealth = 100f
            });
        }
    }

    public static void UpdateAll(WorldState world, float dt)
    {
        UpdateBots(world, dt);
        UpdateTurrets(world, dt);
        UpdateProjectiles(world, dt);
        UpdateLootBags(world, dt);
    }

    private static void UpdateBots(WorldState world, float dt)
    {
        foreach (var bot in world.Bots)
        {
            if (bot.Dead)
            {
                bot.RespawnTimer -= dt;
                if (bot.RespawnTimer <= 0f)
                {
                    bot.Dead = false;
                    bot.Health = bot.MaxHealth;
                    if (bot.HomeIslandId >= 0 && bot.HomeIslandId < world.Islands.Count)
                    {
                        var isl = world.Islands[bot.HomeIslandId];
                        bot.Position = new Vector3(isl.Center.X - 6f, WorldState.GetOuterIslandHeight(isl.Center.X - 6f, isl.Center.Z + 3f, isl), isl.Center.Z + 3f);
                    }
                    else
                    {
                        bot.Position = new Vector3(14f, WorldState.GetCenterIslandHeight(14f, -10f), -10f);
                    }
                }
                continue;
            }

            if (bot.AttackCooldown > 0f) bot.AttackCooldown = MathF.Max(0f, bot.AttackCooldown - dt);
            if (bot.SwingTimer > 0f) bot.SwingTimer = MathF.Max(0f, bot.SwingTimer - dt);
            if (bot.HitFlash > 0f) bot.HitFlash = MathF.Max(0f, bot.HitFlash - dt * 5f);

            float distToPlayer = Vector3.Distance(bot.Position, world.PlayerPos);
            Vector3 desiredTarget;
            float speed;

            if (distToPlayer < 28f)
            {
                desiredTarget = world.PlayerPos;
                speed = 4.9f;
            }
            else if (bot.HomeIslandId >= 0 && bot.HomeIslandId < world.Islands.Count)
            {
                var isl = world.Islands[bot.HomeIslandId];
                float a = world.ElapsedTime * 0.40f;
                desiredTarget = isl.Center + new Vector3(MathF.Cos(a) * 16f, 0f, MathF.Sin(a) * 16f);
                speed = 3.1f;
            }
            else
            {
                desiredTarget = bot.Position;
                speed = 0f;
            }

            Vector2 toTarget = new(desiredTarget.X - bot.Position.X, desiredTarget.Z - bot.Position.Z);
            float dist2D = toTarget.Length();

            if (distToPlayer <= 2.4f)
            {
                bot.Yaw = MathF.Atan2(world.PlayerPos.X - bot.Position.X, world.PlayerPos.Z - bot.Position.Z);
                if (bot.AttackCooldown <= 0f)
                {
                    bot.AttackCooldown = 1.35f;
                    bot.SwingTimer = 0.35f;
                    DamagePlayer(world, 12f, "Вас ударил страж острова (-12 HP)");
                }
            }
            else if (dist2D > 0.6f && speed > 0f)
            {
                Vector2 dir = toTarget / dist2D;
                float nextX = bot.Position.X + dir.X * speed * dt;
                float nextZ = bot.Position.Z + dir.Y * speed * dt;
                float nextY = world.GetWalkableHeight(nextX, nextZ, out _, bot.Position.Y);
                if (nextY > -0.7f)
                {
                    var nextPos = new Vector3(nextX, nextY, nextZ);
                    world.ResolveHorizontalCollisions(ref nextPos, 0.40f);
                    nextPos.Y = world.GetWalkableHeight(nextPos.X, nextPos.Z, out _, bot.Position.Y);
                    bot.Position = nextPos;
                    bot.WalkCycle += dt * speed * 1.4f;
                }
                else
                {
                    bot.WalkCycle = 0f;
                }
                bot.Yaw = MathF.Atan2(dir.X, dir.Y);
            }
        }
    }

    private static void UpdateTurrets(WorldState world, float dt)
    {
        foreach (var st in world.Structures)
        {
            if (st.Kind != BuildKind.Turret) continue;
            if (st.FireCooldown > 0f) st.FireCooldown = MathF.Max(0f, st.FireCooldown - dt);

            if (st.OwnerId == 0)
            {
                BotAgent? nearest = null;
                float bestDist = 28f;
                foreach (var bot in world.Bots)
                {
                    if (bot.Dead) continue;
                    float d = Vector3.Distance(st.Position, bot.Position);
                    if (d < bestDist) { bestDist = d; nearest = bot; }
                }

                if (nearest != null)
                {
                    Vector3 muzzle = st.Position + new Vector3(0f, 1.48f, 0f);
                    Vector3 aimVec = (nearest.Position + new Vector3(0f, 1.1f, 0f)) - muzzle;
                    st.AimYaw = MathF.Atan2(aimVec.X, aimVec.Z);
                    if (st.FireCooldown <= 0f)
                    {
                        st.FireCooldown = 0.72f;
                        Vector3 pDir = Vector3.Normalize(aimVec);
                        world.Projectiles.Add(new Projectile
                        {
                            Position = muzzle + pDir * 0.9f,
                            Velocity = pDir * 46f,
                            OwnerId = 0,
                            Damage = 18f,
                            Life = 1.6f,
                            IsArrow = false
                        });
                        world.QueueSound(SoundEventKind.TurretShoot, muzzle);
                        world.SpawnParticle(muzzle + pDir * 0.9f, pDir * 2f, new Vector3(0.28f, 0.88f, 1.0f), 0.24f, 0.04f, 0.10f, 0f, 4f, true, ParticleMeshKind.Sphere);
                    }
                }
                else
                {
                    st.AimYaw = st.Yaw + MathF.Sin(world.ElapsedTime * 1.1f) * 0.75f;
                }
            }
            else
            {
                // Чужая турель атакует игрока, если подойти слишком близко
                float dist = Vector3.Distance(st.Position, world.PlayerPos);
                if (dist < 20f)
                {
                    Vector3 muzzle = st.Position + new Vector3(0f, 1.48f, 0f);
                    Vector3 aimVec = (world.PlayerPos + new Vector3(0f, 1.1f, 0f)) - muzzle;
                    st.AimYaw = MathF.Atan2(aimVec.X, aimVec.Z);
                    if (st.FireCooldown <= 0f)
                    {
                        st.FireCooldown = 1.25f;
                        Vector3 pDir = Vector3.Normalize(aimVec);
                        world.Projectiles.Add(new Projectile
                        {
                            Position = muzzle + pDir * 0.9f,
                            Velocity = pDir * 34f,
                            OwnerId = 1,
                            Damage = 9f,
                            Life = 1.5f,
                            IsArrow = false
                        });
                        world.QueueSound(SoundEventKind.TurretShoot, muzzle);
                        world.SpawnParticle(muzzle + pDir * 0.9f, pDir * 2f, new Vector3(1.0f, 0.42f, 0.18f), 0.22f, 0.04f, 0.10f, 0f, 4f, true, ParticleMeshKind.Sphere);
                    }
                }
                else
                {
                    st.AimYaw = st.Yaw + MathF.Sin(world.ElapsedTime * 0.9f) * 0.65f;
                }
            }
        }
    }

    private static void UpdateProjectiles(WorldState world, float dt)
    {
        for (int i = world.Projectiles.Count - 1; i >= 0; i--)
        {
            var p = world.Projectiles[i];
            p.Life -= dt;
            if (p.IsArrow)
            {
                p.Velocity.Y -= 14f * dt;
                p.Velocity += world.WindVelocity3D * (2.6f * dt);
            }
            else
            {
                p.Velocity += world.WindVelocity3D * (0.45f * dt);
            }

            p.Position += p.Velocity * dt;

            bool remove = p.Life <= 0f;
            float terrainY = world.GetTerrainHeight(p.Position.X, p.Position.Z);
            float waveY = world.GetWaveHeight(p.Position.X, p.Position.Z);
            float surfaceY = MathF.Max(terrainY, waveY);
            if (!remove && p.Position.Y <= surfaceY)
            {
                remove = true;
                if (waveY > terrainY + 0.15f)
                {
                    world.SpawnParticleBurst(new Vector3(p.Position.X, waveY + 0.05f, p.Position.Z), 6, new Vector3(0f, 2.8f, 0f), 2.0f, 0.8f, 2.4f,
                        new Vector3(0.78f, 0.94f, 1.0f), 0.06f, 0.11f, 0.25f, 0.45f, 13f, 1.2f, false, ParticleMeshKind.Sphere, 0.2f);
                }
                else
                {
                    world.SpawnParticleBurst(p.Position, 5, new Vector3(0f, 1.8f, 0f), 2.2f, 0.8f, 2.6f,
                        new Vector3(0.68f, 0.60f, 0.45f), 0.05f, 0.09f, 0.22f, 0.40f, 14f, 1.5f, false, ParticleMeshKind.Cube, 0.2f);
                }
            }

            if (!remove)
            {
                foreach (var st in world.Structures)
                {
                    if (st.Kind == BuildKind.Wall && p.Position.Y >= st.Position.Y && p.Position.Y <= st.Position.Y + 2.75f)
                    {
                        float c = MathF.Cos(st.Yaw), s = MathF.Sin(st.Yaw);
                        float dx = p.Position.X - st.Position.X, dz = p.Position.Z - st.Position.Z;
                        float lx = dx * c - dz * s, lz = dx * s + dz * c;
                        if (MathF.Abs(lx) <= 1.82f && MathF.Abs(lz) <= 0.22f) { remove = true; break; }
                    }
                    else if (st.Kind == BuildKind.Door && !st.IsOpen && p.Position.Y >= st.Position.Y && p.Position.Y <= st.Position.Y + 2.15f)
                    {
                        float c = MathF.Cos(st.Yaw), s = MathF.Sin(st.Yaw);
                        float dx = p.Position.X - st.Position.X, dz = p.Position.Z - st.Position.Z;
                        float lx = dx * c - dz * s, lz = dx * s + dz * c;
                        if (MathF.Abs(lx) <= 0.68f && MathF.Abs(lz) <= 0.14f) { remove = true; break; }
                    }
                    else if (st.Kind == BuildKind.Ceiling && p.Position.Y >= st.Position.Y - 0.08f && p.Position.Y <= st.Position.Y + 0.30f)
                    {
                        float c = MathF.Cos(st.Yaw), s = MathF.Sin(st.Yaw);
                        float dx = p.Position.X - st.Position.X, dz = p.Position.Z - st.Position.Z;
                        float lx = dx * c - dz * s, lz = dx * s + dz * c;
                        if (MathF.Abs(lx) <= 1.82f && MathF.Abs(lz) <= 1.82f) { remove = true; break; }
                    }
                    else if (st.Kind == BuildKind.Workbench && p.Position.Y >= st.Position.Y && p.Position.Y <= st.Position.Y + 1.05f)
                    {
                        float c = MathF.Cos(st.Yaw), s = MathF.Sin(st.Yaw);
                        float dx = p.Position.X - st.Position.X, dz = p.Position.Z - st.Position.Z;
                        float lx = dx * c - dz * s, lz = dx * s + dz * c;
                        if (MathF.Abs(lx) <= 0.90f && MathF.Abs(lz) <= 0.50f) { remove = true; break; }
                    }
                }
            }

            if (!remove && p.OwnerId == 0)
            {
                foreach (var bot in world.Bots)
                {
                    if (bot.Dead) continue;
                    Vector3 botCenter = bot.Position + new Vector3(0f, 1.05f, 0f);
                    if (Vector3.Distance(p.Position, botCenter) < 1.05f)
                    {
                        DamageBot(world, bot, p.Damage);
                        remove = true;
                        break;
                    }
                }
            }
            else if (!remove && p.OwnerId == 1)
            {
                Vector3 playerCenter = world.PlayerPos + new Vector3(0f, 1.05f, 0f);
                if (Vector3.Distance(p.Position, playerCenter) < 0.95f)
                {
                    DamagePlayer(world, p.Damage, $"Попадание вражеской турели (-{(int)p.Damage} HP)");
                    remove = true;
                }
            }

            if (remove)
                world.Projectiles.RemoveAt(i);
        }
    }

    private static void UpdateLootBags(WorldState world, float dt)
    {
        for (int i = world.LootBags.Count - 1; i >= 0; i--)
        {
            world.LootBags[i].Life -= dt;
            if (world.LootBags[i].Life <= 0f)
                world.LootBags.RemoveAt(i);
        }
    }

    public static void DamageBot(WorldState world, BotAgent bot, float dmg)
    {
        if (bot.Dead) return;
        world.QueueSound(SoundEventKind.Punch, bot.Position);
        world.HitMarkerTimer = 0.16f;
        bot.Health -= dmg;
        bot.HitFlash = 1f;
        Vector3 hitCenter = bot.Position + new Vector3(0f, 1.15f, 0f);
        bool killed = bot.Health <= 0f;
        world.SpawnParticleBurst(hitCenter, killed ? 16 : 8, new Vector3(0f, 2.2f, 0f), 3.4f, 1.8f, 5.2f,
            new Vector3(0.96f, 0.26f, 0.18f), 0.07f, 0.13f, 0.25f, 0.55f, 12f, 1.5f, true, ParticleMeshKind.Crystal, 0.15f);

        if (killed)
        {
            bot.Dead = true;
            bot.Health = 0f;
            bot.RespawnTimer = 35f;
            world.LootBags.Add(new LootBag
            {
                Position = bot.Position,
                Wood = 45,
                Stone = 30,
                Crystal = 2,
                Scrap = 12,
                Life = 90f
            });
            world.ShowToast("Страж повержен! Заберите мешок с лутом [E]");
        }
        else
        {
            world.ShowToast($"Попадание: -{(int)dmg} HP (осталось {(int)bot.Health})");
        }
    }

    public static void DamagePlayer(WorldState world, float dmg, string toast)
    {
        world.QueueSound(SoundEventKind.Punch);
        world.Health = MathF.Max(0f, world.Health - dmg);
        if (world.Health <= 0f)
        {
            world.Health = 100f;
            world.Hydration = 180f;
            world.Calories = 320f;
            var spawn = world.Islands[0];
            world.PlayerPos = new Vector3(
                spawn.Center.X - 5.5f,
                WorldState.GetOuterIslandHeight(spawn.Center.X - 5.5f, spawn.Center.Z + 4.5f, spawn) + 0.2f,
                spawn.Center.Z + 4.5f
            );
            world.PlayerVelY = 0f;
            world.ShowToast("Вы погибли и возродились на стартовом острове!");
        }
        else
        {
            world.ShowToast(toast);
        }
    }
}
