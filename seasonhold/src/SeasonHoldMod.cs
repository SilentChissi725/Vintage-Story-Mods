using System;
using System.Linq;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace SeasonHold
{
    public class SeasonHoldConfig
    {
        /// <summary>Seasons advance only while at least this many players are online. 0 = never hold.</summary>
        public int MinimumPlayers = 3;
        /// <summary>Stop food from spoiling while the season is held.</summary>
        public bool StopFoodSpoilage = true;
        /// <summary>Tell everyone in chat when a hold starts or ends.</summary>
        public bool AnnounceInChat = true;
    }

    public class SeasonHoldMod : ModSystem
    {
        const string ConfigFile = "seasonhold.json";
        const string SaveKey = "seasonhold";
        const string AttrOffset = "seasonHoldOffset";
        const string AttrHeld = "seasonHoldHeld";
        const string AttrNoSpoil = "seasonHoldNoSpoil";

        ICoreAPI api;
        ICoreServerAPI sapi;
        ICoreClientAPI capi;

        SeasonHoldConfig config = new();
        SeasonClock clock = new();
        bool loaded;

        volatile int offsetDays;
        /// <summary>Northern season position of the held date, 0..1. Negative while the season just follows the calendar.</summary>
        volatile float heldRel = -1;
        float? lastSetOverride;
        SolarSphericalCoordsDelegate vanillaSun;
        SolarSphericalCoordsDelegate wrappedSun;

        bool spoilStopped;
        float normalSpoilRate = 1f;

        public override void Start(ICoreAPI api)
        {
            this.api = api;
            wrappedSun = SunCoords;
        }

        // ---------------------------------------------------------------- server

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            try { config = api.LoadModConfig<SeasonHoldConfig>(ConfigFile) ?? new SeasonHoldConfig(); }
            catch (Exception e) { Mod.Logger.Error("Could not read " + ConfigFile + ", using defaults."); Mod.Logger.Error(e); config = new SeasonHoldConfig(); }
            api.StoreModConfig(config, ConfigFile);
            api.Event.OnGetClimate += CorrectHemisphere; // the base game registers earlier, in Start, so this runs after it

            if (api.ModLoader.IsModEnabled("temporalanchor"))
                Mod.Logger.Warning("Temporal Anchor is also installed. It stops the clock completely, including day and night. Remove it.");

            api.Event.SaveGameLoaded += Load;
            api.Event.GameWorldSave += Save;
            api.Event.PlayerJoin += OnPlayerJoin;
            api.Event.PlayerNowPlaying += p => SendTo(p);
            api.Event.ChunkColumnLoaded += OnChunkColumnLoaded;
            api.Event.RegisterGameTickListener(ServerTick, 1000);

            var parsers = api.ChatCommands.Parsers;
            api.ChatCommands.Create("seasonhold")
                .WithDescription("Shows whether the season is held, and the current season date")
                .RequiresPrivilege(Privilege.chat)
                .HandleWith(_ => TextCommandResult.Success(Status()))
                .BeginSubCommand("minplayers")
                    .WithDescription("Players needed online for the season to advance (0 = never hold)")
                    .RequiresPrivilege(Privilege.controlserver)
                    .WithArgs(parsers.IntRange("count", 0, 1000))
                    .HandleWith(args =>
                    {
                        config.MinimumPlayers = (int)args[0];
                        sapi.StoreModConfig(config, ConfigFile);
                        ServerTick(0);
                        return TextCommandResult.Success("Saved. " + Status());
                    })
                .EndSubCommand()
                .BeginSubCommand("stopspoilage")
                    .WithDescription("Whether food stops spoiling while the season is held (on or off)")
                    .RequiresPrivilege(Privilege.controlserver)
                    .WithArgs(parsers.Bool("on/off"))
                    .HandleWith(args =>
                    {
                        config.StopFoodSpoilage = (bool)args[0];
                        sapi.StoreModConfig(config, ConfigFile);
                        ServerTick(0);
                        foreach (var p in sapi.World.AllOnlinePlayers) SendTo(p as IServerPlayer);
                        return TextCommandResult.Success("Saved. " + Status());
                    })
                .EndSubCommand();
        }

        void Load()
        {
            try
            {
                byte[] data = sapi.WorldManager.SaveGame.GetData(SaveKey);
                clock = SeasonClock.Deserialize(data == null ? null : Encoding.UTF8.GetString(data));
            }
            catch (Exception e)
            {
                Mod.Logger.Error("Could not read the saved season state. The season will follow the calendar again.");
                Mod.Logger.Error(e);
                clock = new SeasonClock();
            }
            loaded = true;
        }

        void Save()
        {
            if (loaded) sapi.WorldManager.SaveGame.StoreData(SaveKey, Encoding.UTF8.GetBytes(clock.Serialize()));
        }

        int PlayingCount() => sapi.World.AllOnlinePlayers.Count(p => (p as IServerPlayer)?.ConnectionState == EnumClientState.Playing);

        void ServerTick(float dt)
        {
            if (!loaded || sapi.World.Calendar == null) return;
            var cal = sapi.World.Calendar;

            bool wasHeld = clock.Held;
            bool changed = clock.Update(cal.TotalDays, cal.TotalHours, PlayingCount() < config.MinimumPlayers);

            Apply(clock.OffsetDays, clock.Held && config.StopFoodSpoilage);

            if (!changed) return;
            foreach (var p in sapi.World.AllOnlinePlayers) SendTo(p as IServerPlayer);

            if (wasHeld != clock.Held)
            {
                string msg = clock.Held
                    ? $"The season is on hold ({PlayingCount()} of {config.MinimumPlayers} players online). Days and nights carry on."
                    : "Enough players are online. The season is moving again.";
                Mod.Logger.Notification(msg);
                if (config.AnnounceInChat) sapi.BroadcastMessageToAllGroups(msg, EnumChatType.Notification);
            }
        }

        void SendTo(IServerPlayer player)
        {
            var attr = player?.Entity?.WatchedAttributes;
            if (attr == null) return;
            bool noSpoil = clock.Held && config.StopFoodSpoilage;
            if (attr.GetInt(AttrOffset) != clock.OffsetDays) attr.SetInt(AttrOffset, clock.OffsetDays);
            if (attr.GetBool(AttrHeld) != clock.Held) attr.SetBool(AttrHeld, clock.Held);
            if (attr.GetBool(AttrNoSpoil) != noSpoil) attr.SetBool(AttrNoSpoil, noSpoil);
        }

        string Status()
        {
            var cal = sapi.World.Calendar;
            double inYear = GameMath.Mod(clock.SeasonDays(cal.TotalDays), cal.DaysPerYear);
            int month = Math.Min(11, (int)(inYear / cal.DaysPerYear * 12));
            int day = (int)(inYear - month * cal.DaysPerYear / 12.0) + 1;
            string monthName = new[] { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" }[month];
            string note = SeasonsEnabled() ? "" : " This world is set to a single fixed season, so holding has no effect.";
            return $"Season: {(clock.Held ? "ON HOLD" : "moving")}. Season date: day {day} of {monthName}. " +
                   $"Players online: {PlayingCount()}, needed: {config.MinimumPlayers}. Days held so far: {clock.OffsetDays}. " +
                   $"Food during a hold: {(config.StopFoodSpoilage ? "does not spoil" : "spoils normally")}." + note;
        }

        // ---- food that was not loaded (or whose owner was offline) while the season was held

        void OnPlayerJoin(IServerPlayer player)
        {
            if (!loaded || !config.StopFoodSpoilage || player.InventoryManager?.Inventories == null) return;
            foreach (var inv in player.InventoryManager.Inventories.Values)
            {
                if (inv == null || inv.ClassName == GlobalConstants.creativeInvClassName) continue;
                SkipHeldTime(inv);
            }
        }

        void OnChunkColumnLoaded(Vec2i coord, IWorldChunk[] chunks)
        {
            if (!loaded || !config.StopFoodSpoilage || (clock.Holds.Count == 0 && !clock.Held)) return;
            foreach (var chunk in chunks)
            {
                if (chunk?.BlockEntities == null) continue;
                foreach (var be in chunk.BlockEntities.Values)
                {
                    if (be is IBlockEntityContainer container && container.Inventory != null) SkipHeldTime(container.Inventory);
                }
            }
        }

        void SkipHeldTime(IInventory inv)
        {
            try
            {
                foreach (var slot in inv) if (slot?.Itemstack != null) SkipHeldTime(slot.Itemstack);
            }
            catch (Exception e) { Mod.Logger.VerboseDebug("Could not adjust food in {0}: {1}", inv.InventoryID, e); }
        }

        void SkipHeldTime(ItemStack stack)
        {
            // Unresolved stacks nested inside pots and crocks have no Collectible yet; those are meals, so treat them as food
            bool perishes = stack.Collectible == null ||
                stack.Collectible.GetTransitionableProperties(sapi.World, stack, null)?.Any(p => p?.Type == EnumTransitionType.Perish) == true;

            if (perishes && stack.Attributes["transitionstate"] is ITreeAttribute state && state.HasAttribute("lastUpdatedTotalHours"))
            {
                double last = state.GetDouble("lastUpdatedTotalHours");
                double held = clock.HeldHoursBetween(last, sapi.World.Calendar.TotalHours);
                if (held > 0) state.SetDouble("lastUpdatedTotalHours", last + held);
            }
            SkipNested(stack.Attributes);
        }

        void SkipNested(ITreeAttribute tree)
        {
            foreach (var kv in tree)
            {
                if (kv.Value is ItemstackAttribute inner && inner.value != null) SkipHeldTime(inner.value);
                else if (kv.Value is ITreeAttribute sub && kv.Key != "transitionstate") SkipNested(sub);
            }
        }

        // ---------------------------------------------------------------- client

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            api.Event.OnGetClimate += CorrectHemisphere;
            api.Event.RegisterGameTickListener(ClientTick, 500);
        }

        void ClientTick(float dt)
        {
            var attr = capi.World?.Player?.Entity?.WatchedAttributes;
            if (attr == null || capi.World.Calendar == null) return;
            // In single player the server half shares this process and already controls the spoil rate
            Apply(attr.GetInt(AttrOffset), attr.GetBool(AttrNoSpoil), !capi.IsSinglePlayer);
        }

        // ---------------------------------------------------------------- both sides

        bool SeasonsEnabled()
        {
            string s = api.World.Config?.GetString("seasons");
            return s != "spring" && s != "summer" && s != "fall" && s != "winter";
        }

        void Apply(int offset, bool stopSpoil, bool controlSpoil = true)
        {
            var cal = api.World.Calendar;
            offsetDays = offset;

            if (cal.OnGetSolarSphericalCoords != null && cal.OnGetSolarSphericalCoords != wrappedSun)
            {
                vanillaSun = cal.OnGetSolarSphericalCoords;
                cal.OnGetSolarSphericalCoords = wrappedSun;
            }

            if (SeasonsEnabled())
            {
                if (offset != 0)
                {
                    float rel = SeasonClock.Frac((cal.TotalDays - offset) / cal.DaysPerYear);
                    heldRel = rel;
                    if (capi != null) rel = ClientOverride(cal, rel);
                    // Only touch the calendar when it moved noticeably (about half an hour of game time)
                    if (lastSetOverride == null || Math.Abs(lastSetOverride.Value - rel) > 0.0002f || cal.SeasonOverride == null)
                    {
                        cal.SetSeasonOverride(rel);
                        lastSetOverride = rel;
                    }
                }
                else if (lastSetOverride != null)
                {
                    cal.SetSeasonOverride(null);
                    lastSetOverride = null;
                    heldRel = -1;
                }
            }

            if (!controlSpoil) return;
            if (stopSpoil)
            {
                if (GlobalConstants.PerishSpeedModifier != 0) normalSpoilRate = GlobalConstants.PerishSpeedModifier;
                GlobalConstants.PerishSpeedModifier = 0;
                spoilStopped = true;
            }
            else RestoreSpoilRate();
        }

        bool IsSouth(double posZ) => api.World.Calendar.OnGetLatitude != null && api.World.Calendar.OnGetLatitude(posZ) < 0;

        /// <summary>
        /// The override holds a single season for the whole world. A client only draws the surroundings of one player,
        /// so in the south it can simply use the opposite season. That gives the right leaf and grass colours there.
        /// </summary>
        float ClientOverride(IGameCalendar cal, float north)
        {
            var pos = capi.World?.Player?.Entity?.Pos;
            if (pos == null || !IsSouth(pos.Z)) return north;
            float south = SeasonClock.Frac(north + 0.5);

            // Should this game version turn the override around for the south by itself, do not do it twice
            cal.SetSeasonOverride(south);
            bool flippedByGame = SeasonClock.Apart(cal.GetSeasonRel(pos.AsBlockPos), south) > 0.25;
            float result = flippedByGame ? north : south;
            if (flippedByGame) cal.SetSeasonOverride(result);
            lastSetOverride = result;
            return result;
        }

        /// <summary>
        /// The base game works out temperatures from the override without looking at the hemisphere. This swaps its
        /// seasonal part for the one that belongs to the position, using the same formula as the base game.
        /// </summary>
        void CorrectHemisphere(ref ClimateCondition climate, BlockPos pos, EnumGetClimateMode mode, double totalDays)
        {
            float held = heldRel;
            if (climate == null || mode == EnumGetClimateMode.WorldGenValues || held < 0) return;
            var cal = api.World?.Calendar;
            if (cal?.OnGetLatitude == null || cal.SeasonOverride is not { } used) return;

            double latitude = cal.OnGetLatitude(pos.Z);
            if (latitude >= 0 && capi == null) return; // the server's override is already the northern season
            climate.Temperature += (float)SeasonClock.TemperatureCorrection(latitude, held, used);
        }

        void RestoreSpoilRate()
        {
            if (!spoilStopped) return;
            GlobalConstants.PerishSpeedModifier = normalSpoilRate;
            spoilStopped = false;
        }

        /// <summary>Keeps day length and sun height matching the held season instead of the calendar date.</summary>
        SolarSphericalCoords SunCoords(double posX, double posZ, float yearRel, float dayRel)
        {
            int offset = offsetDays;
            if (offset != 0 && api.World.Calendar is { } cal) yearRel = SeasonClock.Frac(yearRel - (double)offset / cal.DaysPerYear);
            return vanillaSun(posX, posZ, yearRel, dayRel);
        }

        public override void Dispose() => RestoreSpoilRate();
    }
}
