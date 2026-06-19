using Skynomi.Database;
using Skynomi.Utils;
using TerrariaApi.Server;
using TShockAPI;
using TShockAPI.Hooks;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Microsoft.Xna.Framework;
using System.Text.RegularExpressions;

namespace Skynomi.RankSystem
{
    public class Ranks : Loader.ISkynomiExtension, Loader.ISkynomiExtensionReloadable
    {
        public string Name => "Rank System";
        public string Description => "Advanced rank system extension for Skynomi with direct default inheritance";
        public Version Version => new(1, 7, 0);
        public string Author => "Keyou & Gemini";

        private static Config rankConfig = null!;
        private DateTime LastTimelyRun = DateTime.UtcNow;

        public void Initialize()
        {
            rankConfig = Config.Read();
            Database.Initialize();
            
            ServerApi.Hooks.NetGreetPlayer.Register(Loader.GetPlugin(), OnPlayerJoin);
            ServerApi.Hooks.GameUpdate.Register(Loader.GetPlugin(), OnGameUpdate);
            
            GetDataHandlers.PlayerUpdate += OnPlayerUpdate;

            Commands.Initialize();
            CreateGroup(1);
        }

        public void Reload(ReloadEventArgs args)
        {
            bool tempConf = rankConfig.UseParent;
            rankConfig = Config.Read();
            Commands.Reload();
            CreateGroup(2);

            if (tempConf != rankConfig.UseParent)
            {
                Log.Warn(Messages.ParentSettingChanged);
                rankConfig.UseParent = tempConf;
            }
        }

        private void OnPlayerJoin(GreetPlayerEventArgs args)
        {
            var player = TShock.Players[args.Who];
            if (player == null || player.Account == null)
                return;

            Database.CreatePlayer(player.Name);
            var cache = CacheManager.Cache.GetCache<Database.TRank>("Ranks");
            var ranks = rankConfig.Ranks;

            if (cache == null || ranks == null) return;
            if (!cache.TryGetValue(player.Name, out var plrRank)) return;
            
            TShockAPI.Group playerGroup = player.Group;
            Regex regex = new(@"rank_(\d+)");
            Match match = regex.Match(playerGroup.Name);

            if (match.Success)
            {
                if (int.TryParse(match.Groups[1].Value, out int currentRankNum))
                {
                    string expectedRankKey = $"Rank{currentRankNum}";

                    if (plrRank.Rank != expectedRankKey)
                    {
                        if (rankConfig.Ranks.ContainsKey(expectedRankKey))
                        {
                            cache.Modify(player.Name, e =>
                            {
                                e.Rank = expectedRankKey;
                                return e;
                            });
                            player.SendMessage($"Ваш ранг в базе данных был синхронизирован с вашей группой: {expectedRankKey}!", Color.Orange);
                        }
                    }
                }
            }
        }

        private static void CreateGroup(int status)
        {
            if (rankConfig == null || rankConfig.Ranks == null)
            {
                Log.Error("Конфигурация рангов пуста.");
                return;
            }

            // Находим имя базовой группы (обычно "default")
            string defaultGroupName = TShock.Config.Settings.DefaultRegistrationGroupName;
            if (string.IsNullOrEmpty(defaultGroupName))
            {
                defaultGroupName = "default";
            }

            int counter = 1;
            foreach (var key in rankConfig.Ranks)
            {
                string name = "rank_" + counter;
                string prefix = key.Value.Prefix;
                string suffix = key.Value.Suffix;
                
                // ИСПРАВЛЕНО: Теперь для ВСЕХ рангов родителем является исключительно default группа
                string parent = rankConfig.UseParent ? defaultGroupName : "";

                int[] color = key.Value.ChatColor;
                if (color == null || color.Length != 3)
                {
                    color = new[] { 255, 255, 255 };
                }
                
                string chatColor = $"{color[0]},{color[1]},{color[2]}";
                
                // Собираем пермишены: базовые из default + уникальные текущего ранга
                var parentGroup = TShock.Groups.GetGroupByName(parent);
                string parentPermissions = parentGroup != null ? string.Join(",", parentGroup.Permissions) : "";
                
                string cleanedConfigPerms = key.Value.Permission.Replace(" ", ",");
                string permission = string.IsNullOrEmpty(parentPermissions) 
                    ? cleanedConfigPerms 
                    : parentPermissions + "," + cleanedConfigPerms;

                // БЕЗОПАСНОЕ ОБНОВЛЕНИЕ: Никогда не удаляем существующие группы, чтобы избежать сброса в guest
                if (!TShock.Groups.GroupExists(name))
                {
                    TShock.Groups.AddGroup(name, parent, permission, "255,255,255");
                }

                TShock.Groups.UpdateGroup(name, parent, permission, chatColor, suffix, prefix);
                counter++;
            }
        }

        private void OnSecondlyUpdate(EventArgs args)
        {
            var cache = CacheManager.Cache.GetCache<Database.TRank>("Ranks");
            if (cache == null || rankConfig?.Ranks == null) return;

            foreach (TSPlayer player in TShock.Players)
            {
                if (player == null || !player.Active) continue;

                player.IsDisabledForBannedWearable = false;

                if (!cache.TryGetValue(player.Name, out var rankData)) continue;
                string rankName = rankData.Rank;

                if (rankConfig.Ranks.TryGetValue(rankName, out var rank))
                {
                    if (rank.RestrictedItems.Contains(player.TPlayer.inventory[player.TPlayer.selectedItem].type))
                    {
                        string itemName = player.TPlayer.inventory[player.TPlayer.selectedItem].Name;
                        player.Disable($"holding restricted item: {itemName}", TShockAPI.DisableFlags.None);
                        player.SendErrorMessage($"Вы не можете использовать {itemName} на ранге {rankName}!");
                    }

                    if (!Main.ServerSideCharacter || (Main.ServerSideCharacter && player.IsLoggedIn))
                    {
                        foreach (Item item in player.TPlayer.armor)
                        {
                            if (item != null && rank.RestrictedItems.Contains(item.type))
                            {
                                player.SetBuff(BuffID.Frozen, 60, true);
                                player.IsDisabledForBannedWearable = true;
                                player.SendErrorMessage($"Предмет {item.Name} заблокирован для вашего ранга ({rankName})!");
                            }
                        }
                    }
                }
            }

            LastTimelyRun = DateTime.UtcNow;
        }

        private void OnPlayerUpdate(object? sender, GetDataHandlers.PlayerUpdateEventArgs args)
        {
            TSPlayer player = args.Player;
            if (player == null || player.TPlayer == null) return;

            string itemName = player.TPlayer.inventory[args.SelectedItem].Name;
            var cache = CacheManager.Cache.GetCache<Database.TRank>("Ranks");
            if (cache == null || rankConfig?.Ranks == null) return;

            if (!cache.TryGetValue(player.Name, out var rankData)) return;
            string rankName = rankData.Rank;

            if (rankConfig.Ranks.TryGetValue(rankName, out var rank))
            {
                if (rank.RestrictedItems.Contains(player.TPlayer.inventory[args.SelectedItem].type))
                {
                    player.TPlayer.controlUseItem = false;
                    player.Disable($"holding restricted item: {itemName}", TShockAPI.DisableFlags.None);
                    player.SendErrorMessage($"Вы не можете использовать {itemName} на ранге {rankName}!");

                    player.TPlayer.Update(player.TPlayer.whoAmI);
                    NetMessage.SendData((int)PacketTypes.PlayerUpdate, -1, player.Index, NetworkText.Empty, player.Index);

                    args.Handled = true;
                    return;
                }
            }
            args.Handled = false;
        }

        private void OnGameUpdate(EventArgs args)
        {
            if ((DateTime.UtcNow - LastTimelyRun).TotalSeconds >= 1)
            {
                OnSecondlyUpdate(args);
            }
        }
    }
}