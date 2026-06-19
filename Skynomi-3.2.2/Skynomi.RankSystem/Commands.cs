using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Skynomi.Database;
using TShockAPI;

namespace Skynomi.RankSystem
{
    public abstract class Commands
    {
        private static Config rankConfig = null!;
        private static readonly Skynomi.Database.Database database = new();

        public static void Initialize()
        {
            rankConfig = Config.Read();

            TShockAPI.Commands.ChatCommands.Add(new Command(Permissions.Rank, Rank, "rank", "level")
            {
                AllowServer = true,
                HelpText = "Управление рангами:\n/rank up - Повысить ранг за монеты\n/rank down - Понизить ранг\n/rank info <ранг> - Информация о ранге\n/rank list - Список всех рангов"
            });

            TShockAPI.Commands.ChatCommands.Add(new Command(Permissions.ResetRank, ResetRank, "resetrank")
            {
                AllowServer = true,
                HelpText = "Сбросить текущий ранг игрока(ов) обратно на дефолт"
            });
        }

        public static void Reload()
        {
            rankConfig = Config.Read();
        }

        private static void Rank(CommandArgs args)
        {
            try
            {
                string usage = "Использование: /rank <up/down/info/list>";

                if (args.Parameters.Count == 0)
                {
                    args.Player.SendErrorMessage(usage);
                    return;
                }

                string subCommand = args.Parameters[0].ToLower();
                var rankCache = CacheManager.Cache.GetCache<Database.TRank>("Ranks");
                var rankKeys = new List<string>(rankConfig.Ranks.Keys);

                if (subCommand == "up")
                {
                    if (!Utils.Util.CheckPermission(Permissions.RankUp, args)) return;
                    if (!rankCache.TryGetValue(args.Player.Name, out var currentRankData)) return;
                    
                    int currentIndex = rankKeys.IndexOf(currentRankData.Rank);
                    int nextIndex = currentIndex + 1;

                    if (nextIndex < rankKeys.Count)
                    {
                        string nextRankKey = rankKeys[nextIndex];
                        long balance = database.GetBalance(args.Player.Name);
                        long rankCost = rankConfig.Ranks[nextRankKey].Cost;

                        if (balance < rankCost)
                        {
                            args.Player.SendErrorMessage($"Недостаточно баланса для повышения. Нужно еще {Utils.Util.CurrencyFormat((int)(rankCost - balance))}");
                            return;
                        }

                        int highestIndex = rankKeys.IndexOf(currentRankData.HighestRank);

                        if (nextIndex > highestIndex)
                        {
                            foreach (var item in rankConfig.Ranks[nextRankKey].Rewards)
                            {
                                if (int.TryParse(item.Key, out int itemId))
                                {
                                    args.Player.GiveItem(itemId, item.Value);
                                }
                            }
                        }

                        rankCache.Modify(args.Player.Name, e =>
                        {
                            e.Rank = nextRankKey;
                            if (nextIndex > highestIndex) e.HighestRank = nextRankKey;
                            return e;
                        });

                        database.RemoveBalance(args.Player.Name, rankCost);
                        
                        var account = TShock.UserAccounts.GetUserAccountByName(args.Player.Name);
                        if (account != null)
                        {
                            TShock.UserAccounts.SetUserGroup(account, "rank_" + (nextIndex + 1));
                        }

                        if (rankConfig.AnnounceRankUp)
                        {
                            TSPlayer.All.SendInfoMessage($"{args.Player.Name} повысил свой ранг до Уровня {nextIndex + 1}!");
                        }
                        else
                        {
                            args.Player.SendInfoMessage($"Ваш ранг успешно повышен до Уровня {nextIndex + 1}.");
                        }
                    }
                    else
                    {
                        args.Player.SendErrorMessage("Вы уже достигли максимального ранга!");
                    }
                }
                else if (subCommand == "down")
                {
                    if (!Utils.Util.CheckPermission(Permissions.RankDown, args)) return;
                    if (!rankConfig.EnableBlankDown)
                    {
                        args.Player.SendErrorMessage("Понижение рангов отключено в настройках.");
                        return;
                    }

                    if (!rankCache.TryGetValue(args.Player.Name, out var currentRankData)) return;
                    int currentIndex = rankKeys.IndexOf(currentRankData.Rank);

                    if (currentIndex > 0)
                    {
                        string prevRankKey = rankKeys[currentIndex - 1];
                        long refund = rankConfig.Ranks[currentRankData.Rank].Cost / 2;

                        database.AddBalance(args.Player.Name, refund);
                        rankCache.Modify(args.Player.Name, e =>
                        {
                            e.Rank = prevRankKey;
                            return e;
                        });

                        var account = TShock.UserAccounts.GetUserAccountByName(args.Player.Name);
                        if (account != null)
                        {
                            TShock.UserAccounts.SetUserGroup(account, "rank_" + currentIndex);
                        }

                        args.Player.SendInfoMessage($"Ваш ранг понижен до {prevRankKey}. Вам возвращено {Utils.Util.CurrencyFormat(refund)}.");
                    }
                    else
                    {
                        args.Player.SendErrorMessage("Вы на самом минимальном ранге.");
                    }
                }
                else if (subCommand == "info")
                {
                    if (!Utils.Util.CheckPermission(Permissions.RankInfo, args)) return;
                    if (args.Parameters.Count < 2)
                    {
                        args.Player.SendErrorMessage("Использование: /rank info <имя_ранга> (Пример: Rank1)");
                        return;
                    }

                    string rankTarget = args.Parameters[1];
                    if (rankConfig.Ranks.TryGetValue(rankTarget, out var rank))
                    {
                        string rewardsText = rank.Rewards.Count == 0 ? "-" : string.Join(", ", rank.Rewards.Select(x => $"ID {x.Key} ({x.Value}шт)"));

                        string info = $"[c/00FF00:=== Информация о ранге {rankTarget} ===]\n" +
                                      $"[c/0000FF:Префикс:] {rank.Prefix}\n" +
                                      $"[c/0000FF:Суффикс:] {rank.Suffix}\n" +
                                      $"[c/0000FF:Цена повышения:] {Utils.Util.CurrencyFormat(rank.Cost)}\n" +
                                      $"[c/0000FF:Пермишены:] {rank.Permission}\n" +
                                      $"[c/0000FF:Награды:] {rewardsText}";

                        args.Player.SendMessage(info, Color.White);
                    }
                    else
                    {
                        args.Player.SendErrorMessage($"Ранг '{rankTarget}' не найден.");
                    }
                }
                else if (subCommand == "list")
                {
                    if (!Utils.Util.CheckPermission(Permissions.RankList, args)) return;
                    
                    int page = 1;
                    if (args.Parameters.Count > 1 && int.TryParse(args.Parameters[1], out int p)) page = p;

                    int itemsPerPage = 10;
                    int totalPages = (int)Math.Ceiling((double)rankKeys.Count / itemsPerPage);
                    if (page < 1 || page > totalPages) page = 1;

                    args.Player.SendMessage($"[c/00FF00:=== Список рангов (Страница {page} из {totalPages}) ===]", Color.White);
                    int start = (page - 1) * itemsPerPage;
                    
                    for (int i = start; i < start + itemsPerPage && i < rankKeys.Count; i++)
                    {
                        var r = rankConfig.Ranks[rankKeys[i]];
                        string hex = $"{r.ChatColor[0]:X2}{r.ChatColor[1]:X2}{r.ChatColor[2]:X2}";
                        args.Player.SendMessage($"{i + 1}. [c/{hex}:Уровень {i + 1}] — Цена: {r.Cost}", Color.White);
                    }
                }
            }
            catch (Exception ex)
            {
                TShock.Log.Error(ex.ToString());
            }
        }

        private static void ResetRank(CommandArgs args)
        {
            if (args.Parameters.Count < 1)
            {
                args.Player.SendErrorMessage("Использование: /resetrank <имя_игрока/all>");
                return;
            }

            string target = args.Parameters[0];
            var cache = CacheManager.Cache.GetCache<Database.TRank>("Ranks");
            string defaultGroup = "rank_1";

            if (target.ToLower() == "all")
            {
                foreach (var key in cache.GetAllKeys())
                {
                    cache.Modify(key, e => { e.Rank = "Rank1"; e.HighestRank = "Rank1"; return e; });
                    var acc = TShock.UserAccounts.GetUserAccountByName(key);
                    if (acc != null)
                    {
                        TShock.UserAccounts.SetUserGroup(acc, defaultGroup);
                    }
                }
                args.Player.SendSuccessMessage($"Ранги всех игроков сброшены на Rank1, а группы изменены на '{defaultGroup}'.");
                return;
            }

            if (cache.TryGetValue(target, out _))
            {
                cache.Modify(target, e => { e.Rank = "Rank1"; e.HighestRank = "Rank1"; return e; });
                var account = TShock.UserAccounts.GetUserAccountByName(target);
                if (account != null)
                {
                    TShock.UserAccounts.SetUserGroup(account, defaultGroup);
                }
                args.Player.SendSuccessMessage($"Ранг игрока {target} успешно сброшен на Rank1. Группа изменена на '{defaultGroup}'.");
            }
            else
            {
                args.Player.SendErrorMessage($"Игрок {target} не найден в кэше.");
            }
        }
    }
}