using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace TraitBooks
{
    public class TraitBooksConfig
    {
        public int AveragePrice = 40;
        /// <summary>Prices vary by up to this much either way.</summary>
        public int PriceSpread = 6;
        /// <summary>Random trait books each player is offered per restock, on top of the one removal manual.</summary>
        public int TraitBooksPerRestock = 1;
        /// <summary>Any trader whose code or trade list contains one of these words sells the books.</summary>
        public string[] TraderTypes = { "treasurehunter" };
        /// <summary>Trait codes that should never be sold.</summary>
        public string[] NeverSell = Array.Empty<string>();
        /// <summary>Traits without stats that do more than unlock recipes. Sold even when recipes are open to every class.</summary>
        public string[] AlwaysSell = { "technical" };
        /// <summary>Used by the mod to update old settings. Leave as it is.</summary>
        public int ConfigVersion = 0;
    }

    public class TraitBooksMod : ModSystem
    {
        const string ConfigFile = "traitbooks.json";

        ICoreAPI api;
        ICoreServerAPI sapi;
        ICoreClientAPI capi;
        CharacterSystem chars;
        TraitBooksConfig config = new();

        // Client only: the unmodified class traits, because the character screen is fed an adjusted list
        readonly Dictionary<string, string[]> classOriginals = new();

        public override void Start(ICoreAPI api)
        {
            this.api = api;
            api.RegisterItemClass("traitbooks.ItemTraitBook", typeof(ItemTraitBook));
            api.RegisterItemClass("traitbooks.ItemCureBook", typeof(ItemCureBook));
            chars = api.ModLoader.GetModSystem<CharacterSystem>();
        }

        // ---------------------------------------------------------------- trait data

        public Trait GetTrait(string code) => code != null && chars.TraitsByCode.TryGetValue(code, out var t) ? t : null;

        string[] ClassTraits(Entity player)
        {
            string code = player.WatchedAttributes.GetString("characterClass");
            if (code == null) return Array.Empty<string>();
            if (classOriginals.TryGetValue(code, out var orig)) return orig;
            return chars.characterClassesByCode.TryGetValue(code, out var cls) ? cls.Traits ?? Array.Empty<string>() : Array.Empty<string>();
        }

        static string[] Read(Entity player, string key) => player.WatchedAttributes.GetStringArray(key) ?? Array.Empty<string>();
        /// <summary>SetStringArray does not notify clients; SetAttribute does.</summary>
        static void Write(Entity player, string key, string[] values) =>
            player.WatchedAttributes.SetAttribute(key, new StringArrayAttribute(values));

        public static string[] Learned(Entity player) => Read(player, "traitbooksLearned");
        public static string[] Removed(Entity player) => Read(player, "traitbooksRemoved");
        static string[] Extra(Entity player) => Read(player, "extraTraits");

        public List<string> Effective(Entity player) =>
            TraitMath.Effective(ClassTraits(player), Extra(player).Union(Learned(player)), Removed(player));

        public List<string> Negatives(Entity player) =>
            Effective(player).Where(c => GetTrait(c)?.Type == EnumTraitType.Negative).ToList();

        /// <summary>
        /// Positive traits, plus neutral ones that only unlock recipes. When the world lets every class craft everything
        /// (classExclusiveRecipes false), traits that only unlock recipes are useless, so they are left out.
        /// </summary>
        public List<string> Sellable() => chars.traits
            .Where(t => t?.Code != null && !config.NeverSell.Contains(t.Code) &&
                        (t.Type == EnumTraitType.Positive || (t.Type == EnumTraitType.Mixed && (t.Attributes == null || t.Attributes.Count == 0))))
            .Where(t => TraitMath.WorthSelling(t.Attributes?.Count ?? 0, ClassRecipes(), config.AlwaysSell.Contains(t.Code)))
            .Select(t => t.Code).Distinct().ToList();

        bool ClassRecipes() => api.World.Config.GetBool("classExclusiveRecipes", true);

        // ---------------------------------------------------------------- learning and removing (server)

        public bool Learn(EntityPlayer player, string code)
        {
            if (GetTrait(code) == null || Effective(player).Contains(code)) return false;
            Write(player, "traitbooksRemoved", Removed(player).Where(c => c != code).ToArray());
            if (!Effective(player).Contains(code))
                Write(player, "traitbooksLearned", Learned(player).Append(code).ToArray());
            Reapply(player);
            return true;
        }

        public bool Cure(EntityPlayer player, string code)
        {
            if (!Negatives(player).Contains(code)) return false;
            Write(player, "extraTraits", Extra(player).Where(c => c != code).ToArray());
            Write(player, "traitbooksLearned", Learned(player).Where(c => c != code).ToArray());
            Write(player, "traitbooksRemoved", Removed(player).Append(code).Distinct().ToArray());
            Reapply(player);
            return true;
        }

        void Reset(EntityPlayer player)
        {
            var learned = Learned(player);
            Write(player, "extraTraits", Extra(player).Where(c => !learned.Contains(c)).ToArray());
            Write(player, "traitbooksLearned", Array.Empty<string>());
            Write(player, "traitbooksRemoved", Array.Empty<string>());
            Reapply(player);
        }

        /// <summary>
        /// Puts the player's recipe unlocks and stats in line with their traits. Does nothing when they already match,
        /// so it can run regularly: if the game or another mod drops a learned trait, it comes back within seconds.
        /// </summary>
        void Reapply(EntityPlayer player)
        {
            if (player?.Stats == null || chars.TraitsByCode.Count == 0) return;
            if (player.WatchedAttributes.GetString("characterClass") == null) return;

            var learned = Learned(player);
            var extra = Extra(player);
            if (learned.Except(extra).Any())
                Write(player, "extraTraits", extra.Union(learned).ToArray());

            // Leave players who never used a book exactly as the base game made them
            if (learned.Length == 0 && Removed(player).Length == 0 && !player.WatchedAttributes.GetBool("traitbooksTouched")) return;
            if (!player.WatchedAttributes.GetBool("traitbooksTouched")) player.WatchedAttributes.SetBool("traitbooksTouched", true);

            var traits = Effective(player).Select(GetTrait).Where(t => t?.Attributes != null).ToList();
            var blends = new Dictionary<string, EnumStatBlendType>();
            foreach (var t in traits)
                if (t.AttributeBlendTypes != null)
                    foreach (var b in t.AttributeBlendTypes) blends[b.Key] = b.Value;

            var multiplied = blends.Where(b => b.Value == EnumStatBlendType.FlatMultiply).Select(b => b.Key).ToHashSet();
            var wanted = TraitMath.SumStats(traits.Select(t => t.Attributes), multiplied);

            var current = new Dictionary<string, float>();
            foreach (var stat in player.Stats)
                if (stat.Value.ValuesByKey.TryGetValue("trait", out var v)) current[stat.Key] = v.Value;

            bool changed = false;
            foreach (var stat in current.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
            {
                player.Stats.Remove(stat, "trait");
                changed = true;
            }
            foreach (var w in wanted)
            {
                if (current.TryGetValue(w.Key, out float have) && Math.Abs(have - w.Value) < 0.0001f) continue;
                player.Stats.Set(w.Key, "trait", w.Value, true);
                if (blends.TryGetValue(w.Key, out var blend)) player.Stats[w.Key].BlendType = blend;
                changed = true;
            }
            if (changed) player.GetBehavior<EntityBehaviorHealth>()?.MarkDirty();
        }

        // ---------------------------------------------------------------- server

        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            try { config = api.LoadModConfig<TraitBooksConfig>(ConfigFile) ?? new TraitBooksConfig(); }
            catch (Exception e) { Mod.Logger.Error("Could not read " + ConfigFile + ", using defaults."); Mod.Logger.Error(e); config = new TraitBooksConfig(); }
            if (config.ConfigVersion < 2)
            {
                if (config.TraitBooksPerRestock == 2) config.TraitBooksPerRestock = 1; // the old default
                config.ConfigVersion = 2;
            }
            config.TraderTypes ??= Array.Empty<string>();
            config.NeverSell ??= Array.Empty<string>();
            config.AlwaysSell ??= Array.Empty<string>();
            api.StoreModConfig(config, ConfigFile);

            foreach (var other in new[] { "traitacquirer", "traitacquirermoddedclasses", "traitacquirercoral" })
                if (api.ModLoader.IsModEnabled(other)) Mod.Logger.Warning(other + " is also installed. It changes the same stats, so use one or the other.");

            api.Event.PlayerNowPlaying += p => Reapply(p.Entity);
            api.Event.RegisterGameTickListener(_ => { foreach (var p in sapi.World.AllOnlinePlayers) Reapply(p.Entity); }, 3000);
            api.Event.OnEntityLoaded += HookTrader;
            api.Event.OnEntitySpawn += HookTrader;
            api.Event.OnEntityDespawn += (entity, _) => hooked.Remove(entity.EntityId);
            RegisterCommands();
        }

        bool IsBookTrader(EntityTradingHumanoid trader)
        {
            string list = trader.Properties?.Attributes?["tradePropsFile"].AsString("") ?? "";
            string code = trader.Code?.Path ?? "";
            return config.TraderTypes.Any(t => !string.IsNullOrEmpty(t) && (list.Contains(t) || code.Contains(t)));
        }

        // Only one player can trade with a trader at a time, so each player gets a personal offer that is
        // put into the trader's last selling slots at the moment that player opens the trade window.

        readonly HashSet<long> hooked = new();

        void HookTrader(Entity entity)
        {
            if (entity is not EntityTradingHumanoid trader || !IsBookTrader(trader) || !hooked.Add(trader.EntityId)) return;
            trader.WatchedAttributes.RegisterModifiedListener("tradingPlayerUID", () =>
            {
                try { ShowPersonalOffer(trader); }
                catch (Exception e) { Mod.Logger.Error("Could not stock trader " + trader.Code); Mod.Logger.Error(e); }
            });
        }

        static bool IsOurs(ItemStack stack) => stack?.Collectible is ItemReadOnce;
        static string OfferCode(ItemStack stack) => stack?.Collectible is ItemCureBook ? OfferLine.Cure : stack?.Attributes.GetString("trait");

        static IEnumerable<ItemStack> CarriedBooks(IServerPlayer player) => player.InventoryManager.Inventories.Values
            .Where(inv => inv != null && inv.ClassName != GlobalConstants.creativeInvClassName && inv is not InventoryTrader)
            .SelectMany(inv => inv).Select(slot => slot?.Itemstack).Where(IsOurs);

        /// <summary>Traits the player has, plus those they already carry an unread book for.</summary>
        HashSet<string> KnownOrCarried(IServerPlayer player)
        {
            var known = Effective(player.Entity).ToHashSet();
            foreach (var stack in CarriedBooks(player))
                if (stack.Collectible is ItemTraitBook && OfferCode(stack) is { } code) known.Add(code);
            return known;
        }

        static int CarriedCureBooks(IServerPlayer player) =>
            CarriedBooks(player).Where(s => s.Collectible is ItemCureBook).Sum(s => s.StackSize);

        int RandomPrice()
        {
            int spread = Math.Max(0, config.PriceSpread);
            return Math.Max(1, config.AveragePrice + sapi.World.Rand.Next(-spread, spread + 1));
        }

        void ShowPersonalOffer(EntityTradingHumanoid trader)
        {
            string uid = trader.WatchedAttributes.GetString("tradingPlayerUID");
            if (uid == null || trader.Inventory == null || trader.TradeProps == null) return;
            if (sapi.World.PlayerByUid(uid) is not IServerPlayer player || player.Entity == null) return;

            double restock = trader.WatchedAttributes.GetDouble("lastRefreshTotalDays", 0);
            var slots = trader.Inventory.SellingSlots;
            var stored = trader.Attributes.GetTreeAttribute("traitbooksOffers");
            var offers = new Dictionary<string, List<OfferLine>>();
            if (stored != null && stored.GetDouble("restock") == restock)
                foreach (var kv in stored)
                    if (kv.Value is StringArrayAttribute lines) offers[kv.Key] = lines.value.Select(OfferLine.Parse).ToList();

            // Remember what the previous visitor bought
            string owner = trader.Attributes.GetString("traitbooksOwner");
            if (owner != null && offers.TryGetValue(owner, out var before))
                foreach (var line in before)
                    foreach (var slot in slots)
                        if (IsOurs(slot.Itemstack) && OfferCode(slot.Itemstack) == line.Code && slot.TradeItem != null) line.Stock = slot.TradeItem.Stock;

            if (!offers.TryGetValue(uid, out var offer))
            {
                bool negativesLeft = Negatives(player.Entity).Count > CarriedCureBooks(player);
                offers[uid] = offer = Offers.Create(Sellable(), KnownOrCarried(player), negativesLeft, Math.Clamp(config.TraitBooksPerRestock, 0, 8), RandomPrice, sapi.World.Rand);
            }

            foreach (var slot in slots)
                if (IsOurs(slot.Itemstack)) { slot.Itemstack = null; slot.TradeItem = null; slot.MarkDirty(); }

            int index = slots.Length - 1;
            foreach (var line in offer)
            {
                var stack = line.Code == OfferLine.Cure ? NewCureBook() : NewTraitBook(line.Code);
                if (stack == null) continue;
                var slot = slots[index--];
                slot.SetTradeItem(new ResolvedTradeItem { Stack = stack, Price = line.Price, Stock = line.Stock, Restock = new RestockOpts(), SupplyDemand = new SupplyDemandOpts() });
                slot.MarkDirty();
            }

            var save = new TreeAttribute();
            save.SetDouble("restock", restock);
            foreach (var kv in offers) save[kv.Key] = new StringArrayAttribute(kv.Value.Select(l => l.ToString()).ToArray());
            trader.Attributes.SetAttribute("traitbooksOffers", save);
            trader.Attributes.SetString("traitbooksOwner", uid);
            sapi.WorldManager.GetChunk(trader.Pos.AsBlockPos)?.MarkModified();

            // The same update the game sends after a purchase (packet 1234)
            var tree = new TreeAttribute();
            trader.Inventory.ToTreeAttributes(tree);
            sapi.Network.SendEntityPacket(player, trader.EntityId, 1234, tree.ToBytes());
        }

        /// <summary>Forgets all personal offers on loaded traders, so everyone gets new ones on their next visit.</summary>
        int RenewOffers()
        {
            int count = 0;
            foreach (var entity in sapi.World.LoadedEntities.Values)
            {
                if (entity is not EntityTradingHumanoid trader || !IsBookTrader(trader)) continue;
                trader.Attributes.RemoveAttribute("traitbooksOffers");
                trader.Attributes.RemoveAttribute("traitbooksOwner");
                count++;
            }
            return count;
        }

        ItemStack NewTraitBook(string trait)
        {
            var item = sapi.World.GetItem(new AssetLocation("traitbooks", "traitbook"));
            if (item == null) return null;
            var stack = new ItemStack(item);
            stack.Attributes.SetString("trait", trait);
            return stack;
        }

        ItemStack NewCureBook()
        {
            var item = sapi.World.GetItem(new AssetLocation("traitbooks", "curebook"));
            return item == null ? null : new ItemStack(item);
        }

        void RegisterCommands()
        {
            var parsers = sapi.ChatCommands.Parsers;
            sapi.ChatCommands.Create("traitbooks")
                .WithDescription("Trait Books admin tools")
                .RequiresPrivilege(Privilege.controlserver)
                .BeginSubCommand("list").WithDescription("All traits that can be sold as books")
                    .HandleWith(_ => TextCommandResult.Success("Sold as books: " + string.Join(", ", Sellable()) + (ClassRecipes() ? "" : ". Recipe-only traits are left out because every class can craft everything in this world.")))
                .EndSubCommand()
                .BeginSubCommand("show").WithDescription("A player's current traits").WithArgs(parsers.OnlinePlayer("player"))
                    .HandleWith(a =>
                    {
                        var e = ((IPlayer)a[0]).Entity;
                        return TextCommandResult.Success($"Has: {string.Join(", ", Effective(e))}. Learned: {string.Join(", ", Learned(e))}. Removed: {string.Join(", ", Removed(e))}.");
                    })
                .EndSubCommand()
                .BeginSubCommand("give").WithDescription("Give a book: a trait code, or 'cure' for the removal manual")
                    .WithArgs(parsers.OnlinePlayer("player"), parsers.Word("trait"))
                    .HandleWith(a =>
                    {
                        var e = ((IPlayer)a[0]).Entity;
                        string code = (string)a[1];
                        if (code != "cure" && GetTrait(code) == null) return TextCommandResult.Error("There is no trait called " + code + ". See /traitbooks list.");
                        var stack = code == "cure" ? NewCureBook() : NewTraitBook(code);
                        if (stack == null) return TextCommandResult.Error("The book item did not load. Check the server log.");
                        if (!e.TryGiveItemStack(stack)) sapi.World.SpawnItemEntity(stack, e.Pos.XYZ);
                        return TextCommandResult.Success("Book given.");
                    })
                .EndSubCommand()
                .BeginSubCommand("restock").WithDescription("New book offers for everyone at every loaded book trader")
                    .HandleWith(_ => TextCommandResult.Success($"Renewed the books of {RenewOffers()} trader(s). Reopen the trade window to see them."))
                .EndSubCommand()
                .BeginSubCommand("reset").WithDescription("Undo everything a player gained or removed with books").WithArgs(parsers.OnlinePlayer("player"))
                    .HandleWith(a =>
                    {
                        Reset(((IPlayer)a[0]).Entity);
                        return TextCommandResult.Success("Back to class traits.");
                    })
                .EndSubCommand();
        }

        // ---------------------------------------------------------------- client: keep the Traits tab truthful

        public override void StartClientSide(ICoreClientAPI api)
        {
            capi = api;
            api.Event.RegisterGameTickListener(UpdateTraitsTab, 1000);
        }

        void UpdateTraitsTab(float dt)
        {
            var player = capi.World?.Player?.Entity;
            string code = player?.WatchedAttributes.GetString("characterClass");
            if (code == null) return;

            // Put back classes the player is no longer using
            foreach (var other in classOriginals.Keys.Where(k => k != code).ToList())
            {
                if (chars.characterClassesByCode.TryGetValue(other, out var cls)) cls.Traits = classOriginals[other];
                classOriginals.Remove(other);
            }

            if (!chars.characterClassesByCode.TryGetValue(code, out var own) || own.Traits == null) return;
            if (!classOriginals.ContainsKey(code)) classOriginals[code] = own.Traits;

            var shown = Effective(player).Where(c => GetTrait(c) != null).ToArray();
            if (!shown.SequenceEqual(own.Traits)) own.Traits = shown;
        }

        // ---------------------------------------------------------------- text

        public string TraitName(string code)
        {
            if (code == null) return "?";
            string plain = Lang.GetIfExists("traitname-" + code) ?? Lang.GetIfExists("trait-" + code) ?? code;
            plain = Regex.Replace(plain, "<[^>]*>", "").Replace("•", "").Replace("({0})", "").Trim();
            return plain.Length == 0 ? code : char.ToUpper(plain[0]) + plain.Substring(1);
        }

        public string TraitEffects(string code)
        {
            var trait = GetTrait(code);
            if (trait == null) return "";
            var parts = new List<string>();
            foreach (var val in trait.Attributes ?? new Dictionary<string, double>())
                parts.Add(Lang.Get(string.Format(GlobalConstants.DefaultCultureInfo, "charattribute-{0}-{1}", val.Key, val.Value)));
            string desc = parts.Count > 0 ? string.Join(", ", parts) : Lang.GetIfExists("traitdesc-" + code);
            return desc ?? "";
        }
    }
}
