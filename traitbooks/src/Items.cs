using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace TraitBooks
{
    /// <summary>Hold right click for two seconds to read. The book is used up only if it did something.</summary>
    public abstract class ItemReadOnce : Item
    {
        const float ReadSeconds = 2f;
        protected TraitBooksMod mod;

        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);
            mod = api.ModLoader.GetModSystem<TraitBooksMod>();
        }

        /// <returns>null if the player can use it, otherwise the reason why not</returns>
        protected abstract string Refusal(ItemStack stack, EntityPlayer player);
        protected abstract string Use(ItemStack stack, EntityPlayer player);

        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            if (byEntity is not EntityPlayer player || slot.Empty) return;
            handling = EnumHandHandling.PreventDefault;
            if (!firstEvent) return;

            string refusal = Refusal(slot.Itemstack, player);
            if (refusal != null) (api as ICoreClientAPI)?.TriggerIngameError(this, "traitbooks", refusal);
            else api.World.PlaySoundAt(new AssetLocation("sounds/held/bookturn*"), player, player.Player);
        }

        public override bool OnHeldInteractStep(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            if (byEntity is not EntityPlayer player || slot.Empty || Refusal(slot.Itemstack, player) != null) return false;
            return secondsUsed < ReadSeconds;
        }

        public override void OnHeldInteractStop(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            if (secondsUsed < ReadSeconds - 0.1f || api.Side != EnumAppSide.Server || byEntity is not EntityPlayer player || slot.Empty) return;
            if (Refusal(slot.Itemstack, player) != null) return;

            string message = Use(slot.Itemstack, player);
            if (message == null) return;
            slot.TakeOut(1);
            slot.MarkDirty();
            (player.Player as IServerPlayer)?.SendMessage(GlobalConstants.GeneralChatGroup, message, EnumChatType.Notification);
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot) => new[]
        {
            new WorldInteraction { ActionLangCode = "traitbooks:help-read", MouseButton = EnumMouseButton.Right }
        };
    }

    public class ItemTraitBook : ItemReadOnce
    {
        static string TraitOf(ItemStack stack) => stack?.Attributes?.GetString("trait");

        protected override string Refusal(ItemStack stack, EntityPlayer player)
        {
            string code = TraitOf(stack);
            if (mod.GetTrait(code) == null) return Lang.Get("traitbooks:blank");
            return mod.Effective(player).Contains(code) ? Lang.Get("traitbooks:already-known", mod.TraitName(code)) : null;
        }

        protected override string Use(ItemStack stack, EntityPlayer player)
        {
            string code = TraitOf(stack);
            return mod.Learn(player, code) ? Lang.Get("traitbooks:learned", mod.TraitName(code)) : null;
        }

        public override string GetHeldItemName(ItemStack stack)
        {
            string code = TraitOf(stack);
            return code == null ? Lang.Get("traitbooks:item-traitbook") : Lang.Get("traitbooks:book-title", mod.TraitName(code));
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            string code = TraitOf(inSlot.Itemstack);
            if (code != null)
            {
                dsc.AppendLine(Lang.Get("traitbooks:teaches", mod.TraitName(code)));
                string effects = mod.TraitEffects(code);
                if (effects.Length > 0) dsc.AppendLine(effects);
                if (world is IClientWorldAccessor cw && cw.Player?.Entity != null && mod.Effective(cw.Player.Entity).Contains(code))
                    dsc.AppendLine("<font color=\"#ffb84d\">" + Lang.Get("traitbooks:owned") + "</font>");
            }
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
        }
    }

    public class ItemCureBook : ItemReadOnce
    {
        SkillItem[] modes;
        string modesKey;

        /// <summary>The negative trait picked in the F menu, or the first one if nothing valid was picked.</summary>
        string Target(ItemStack stack, EntityPlayer player)
        {
            var negatives = mod.Negatives(player);
            string picked = stack.Attributes.GetString("cure");
            return negatives.Contains(picked) ? picked : negatives.FirstOrDefault();
        }

        protected override string Refusal(ItemStack stack, EntityPlayer player) =>
            Target(stack, player) == null ? Lang.Get("traitbooks:nothing-to-remove") : null;

        protected override string Use(ItemStack stack, EntityPlayer player)
        {
            string code = Target(stack, player);
            return mod.Cure(player, code) ? Lang.Get("traitbooks:removed", mod.TraitName(code)) : null;
        }

        public override SkillItem[] GetToolModes(ItemSlot slot, IClientPlayer forPlayer, BlockSelection blockSel)
        {
            var negatives = mod.Negatives(forPlayer.Entity);
            if (negatives.Count == 0 || api is not ICoreClientAPI capi) return null;

            string key = string.Join("|", negatives);
            if (key != modesKey)
            {
                DisposeModes();
                modes = negatives.Select(c => new SkillItem
                {
                    Code = new AssetLocation("traitbooks", c.Replace(':', '-').ToLowerInvariant()),
                    Name = Lang.Get("traitbooks:remove-choice", mod.TraitName(c), mod.TraitEffects(c))
                }.WithLetterIcon(capi, mod.TraitName(c).Substring(0, Math.Min(2, mod.TraitName(c).Length)))).ToArray();
                modesKey = key;
            }
            return modes;
        }

        public override int GetToolMode(ItemSlot slot, IPlayer byPlayer, BlockSelection blockSelection) =>
            slot.Empty ? 0 : Math.Max(0, mod.Negatives(byPlayer.Entity).IndexOf(Target(slot.Itemstack, byPlayer.Entity)));

        public override void SetToolMode(ItemSlot slot, IPlayer byPlayer, BlockSelection blockSelection, int toolMode)
        {
            var negatives = mod.Negatives(byPlayer.Entity);
            if (slot.Empty || toolMode < 0 || toolMode >= negatives.Count) return;
            slot.Itemstack.Attributes.SetString("cure", negatives[toolMode]);
            slot.MarkDirty();
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            dsc.AppendLine(Lang.Get("traitbooks:curebook-desc"));
            if (world is IClientWorldAccessor cw && cw.Player?.Entity != null)
            {
                string target = Target(inSlot.Itemstack, cw.Player.Entity);
                dsc.AppendLine(target == null
                    ? "<font color=\"#ffb84d\">" + Lang.Get("traitbooks:nothing-to-remove") + "</font>"
                    : Lang.Get("traitbooks:will-remove", mod.TraitName(target)));
            }
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
        }

        void DisposeModes()
        {
            foreach (var m in modes ?? Array.Empty<SkillItem>()) m?.Dispose();
            modes = null;
            modesKey = null;
        }

        public override void OnUnloaded(ICoreAPI api)
        {
            DisposeModes();
            base.OnUnloaded(api);
        }
    }
}
