using TerrariaApi.Server;
using TShockAPI;
using Terraria;
using Microsoft.Xna.Framework;
using TShockAPI.Hooks;
using System.Data;
using System.Text;

namespace Skynomi
{
    [ApiVersion(2, 1)]
    public class SkynomiPlugin : TerrariaPlugin
    {
        public override string Author => "Keyou";
        public override string Description => "Terraria Economy System";
        public override string Name => "Skynomi";
        public override Version Version => new(3, 2, 1);

        public static Config Config { get; set; } = null!;
        private Database.Database database = null!;

        private System.Collections.Concurrent.ConcurrentDictionary<int, NpcInteraction> npcInteractions = new();
        public static string timeBoot { get; set; } = string.Empty;

        public static SkynomiPlugin Instance { get; private set; } = null!;

        public SkynomiPlugin(Main game) : base(game)
        {
            Instance = this;
        }

        public override void Initialize()
        {
            timeBoot = DateTime.Now.ToString("yyyy-MM-dd-HH-mm");
            Config = Config.Read();
            database = new Database.Database();
            database.InitializeDatabase();
            database.BalanceInitialize();

            ServerApi.Hooks.GamePostInitialize.Register(this, OnPostInitialize);
            ServerApi.Hooks.NpcKilled.Register(this, OnNpcKilled);
            ServerApi.Hooks.NpcStrike.Register(this, OnNpcHit);
            ServerApi.Hooks.NetGreetPlayer.Register(this, OnPlayerJoin);
            ServerApi.Hooks.GameUpdate.Register(this, OnGameUpdate);

            GeneralHooks.ReloadEvent += Reload;
            GetDataHandlers.KillMe += PlayerDead;

            Commands.Initialize();
            Utils.Util.Initialize();
            Utils.Loader.Initialize();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Utils.Loader.Dispose();

                ServerApi.Hooks.GamePostInitialize.Deregister(this, OnPostInitialize);
                ServerApi.Hooks.NpcKilled.Deregister(this, OnNpcKilled);
                ServerApi.Hooks.NpcStrike.Deregister(this, OnNpcHit);
                ServerApi.Hooks.NetGreetPlayer.Deregister(this, OnPlayerJoin);
                ServerApi.Hooks.GameUpdate.Deregister(this, OnGameUpdate);

                GeneralHooks.ReloadEvent -= Reload;
                GetDataHandlers.KillMe -= PlayerDead;

                Utils.Log.General(Utils.Messages.CacheSaving);
                Database.CacheManager.StopAutoSave();
                Database.CacheManager.SaveAll();
                Utils.Log.Info(Utils.Messages.CacheSaved);
                Database.Database.Close();
            }
            base.Dispose(disposing);
        }

        public void Reload(ReloadEventArgs args)
        {
            Config = Config.Read();

            Database.Database.Close();
            database = new Database.Database();
            database.InitializeDatabase();
            Database.Database.PostInitialize();

            Commands.Reload();
            Utils.Util.Reload();
            Utils.Loader.Reload(args);

            args.Player.SendSuccessMessage(Utils.Messages.Reload);
        }

        private void OnPostInitialize(EventArgs args)
        {
            Database.Database.PostInitialize();
            Utils.Loader.PostInitialize(args);
        }

        private void OnPlayerJoin(GreetPlayerEventArgs args)
        {
            var player = TShock.Players[args.Who];
            if (player != null)
            {
                database.CreatePlayer(player.Name);
            }
        }

        private DateTime lastCleanup = DateTime.UtcNow;
        private void OnGameUpdate(EventArgs args)
        {
            if ((DateTime.UtcNow - lastCleanup).TotalSeconds < 15) return;
            lastCleanup = DateTime.UtcNow;

            foreach (var id in npcInteractions.Keys)
            {
                if (!Main.npc[id].active)
                {
                    npcInteractions.TryRemove(id, out _);
                }
            }
        }

        private void OnNpcHit(NpcStrikeEventArgs args)
        {
            if (args.Npc == null || args.Player == null) return;

            int npcId = args.Npc.whoAmI;
            TSPlayer player = TShock.Players[args.Player.whoAmI];
            if (player == null || !player.Active) return;

            if (Config.BlacklistNpc.Contains(args.Npc.netID))
                return;

            string playerName = player.Name;

            var interaction = npcInteractions.GetOrAdd(npcId, _ => new NpcInteraction());

            lock (interaction)
            {
                interaction.HitPlayers.Add(playerName);

                if (!interaction.DamageByPlayers.ContainsKey(playerName))
                    interaction.DamageByPlayers[playerName] = 0;

                int cappedDamage = Math.Min(args.Damage, args.Npc.life);
                interaction.DamageByPlayers[playerName] += cappedDamage;
                interaction.HitTimes[playerName] = DateTime.UtcNow;
            }
        }

        private void OnNpcKilled(NpcKilledEventArgs args)
        {
            if (args.npc == null) return;

            try
            {
                int npcWho = args.npc.whoAmI;
                if (args.npc.lastInteraction < 0 || args.npc.lastInteraction >= TShock.Players.Length)
                {
                    npcInteractions.TryRemove(npcWho, out _);
                    return;
                }

                if (Config.BlacklistNpc.Contains(args.npc.netID))
                {
                    npcInteractions.TryRemove(npcWho, out _);
                    return;
                }

                var killer = TShock.Players[args.npc.lastInteraction];
                if (killer == null || !killer.Active)
                {
                    npcInteractions.TryRemove(npcWho, out _);
                    return;
                }

                if (args.npc.SpawnedFromStatue && !Config.RewardFromStatue)
                {
                    npcInteractions.TryRemove(npcWho, out _);
                    return;
                }

                if ((args.npc.friendly || args.npc.CountsAsACritter) && !Config.RewardFromFriendlyNpc)
                {
                    npcInteractions.TryRemove(npcWho, out _);
                    return;
                }

                if (!npcInteractions.TryRemove(npcWho, out var interaction)) return;

                int totalDamage = interaction.DamageByPlayers.Values.Sum();
                if (totalDamage == 0) return;

                string rewardFormula = args.npc.boss ? Config.BossReward : Config.NpcReward;
                rewardFormula = rewardFormula.Replace("{hp}", args.npc.lifeMax.ToString());

                int baseReward;
                try
                {
                    var result = new DataTable().Compute(rewardFormula, null);
                    baseReward = Convert.ToInt32(result);
                }
                catch
                {
                    Utils.Log.Error($"Invalid reward formula: {rewardFormula}");
                    return;
                }

                Random random = new();

                foreach (var (playerName, playerDamage) in interaction.DamageByPlayers)
                {
                    double damagePercentage = (double)playerDamage / totalDamage;
                    long playerReward = (long)(baseReward * damagePercentage);

                    double chance = random.NextDouble() * 100;
                    if (chance > Config.RewardChance) continue;

                    if (playerName == killer.Name)
                    {
                        playerReward += (int)(baseReward * 0.1);
                    }

                    var player = TShock.Players.FirstOrDefault(p => p?.Active == true && p.Name == playerName);
                    if (player != null)
                    {
                        if (playerReward > 0)
                        {
                            database.AddBalance(player.Name, playerReward);
                            ShowFloatingText(player, playerReward, NPC.GetFullnameByID(args.npc.netID));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Utils.Log.Error(ex.ToString());
            }
        }

        // Параметр 'sender' сделан nullable (object? sender), чтобы убрать warning CS8622
        private void PlayerDead(object? sender, GetDataHandlers.KillMeEventArgs args)
        {
            if (args.Player == null || !args.Player.Active) return;

            if (args.Player.IsLoggedIn && Config.DropOnDeath > 0)
            {
                long playerBalance = database.GetBalance(args.Player.Name);
                var toLose = (long)(playerBalance * (Config.DropOnDeath / 100));
                database.RemoveBalance(args.Player.Name, toLose);
                args.Player.SendMessage($"You lost {Utils.Util.CurrencyFormat(toLose)} from dying!", Color.Orange);
            }
        }

        #region Floating Text
        private CancellationTokenSource? floatingTextCancelToken;
        private readonly object _textLock = new object();

        private void ShowFloatingText(TSPlayer player, long amount, string from)
        {
            if (player?.Active != true) return;

            long balance = database.GetBalance(player.Name);
            var position = player.TPlayer.position;

            if (Utils.Util.GetPlatform(player) == "PC")
            {
                lock (_textLock)
                {
                    floatingTextCancelToken?.Cancel();
                    floatingTextCancelToken?.Dispose();
                    floatingTextCancelToken = new CancellationTokenSource();
                }

                string message = string.Format("{5}[c/ff9900:[Skynomi][c/ff9900:]]{6}\r\n{0}{1}\r\n{2}\r\n[c/ffff00:Bal:] {3}{4}",
                    "+",
                    Utils.Util.CurrencyFormat(amount),
                    $"[c/00ff26:for {from}]" + RepeatEmptySpaces(100),
                    Utils.Util.CurrencyFormat(balance),
                    RepeatLineBreaks(69),
                    RepeatLineBreaks(1),
                    RepeatEmptySpaces(100));

                player.SendData(PacketTypes.Status, message, 0);

                var token = floatingTextCancelToken.Token;
                Task.Delay(5000, token).ContinueWith(t =>
                {
                    if (player.Active)
                    {
                        player.SendData(PacketTypes.Status, "", 0);
                    }
                }, TaskScheduler.Default);
            }
            else
            {
                position.Y -= 48f;
                string text = $"+ {Utils.Util.CurrencyFormat(amount)}";
                player.SendData(PacketTypes.CreateCombatTextExtended, text, (int)Color.Blue.PackedValue, position.X, position.Y);
            }
        }

        protected string RepeatLineBreaks(int number)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < number; i++) sb.Append("\r\n");
            return sb.ToString();
        }

        protected string RepeatEmptySpaces(int number)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < number; i++) sb.Append(" ");
            return sb.ToString();
        }
        #endregion
    }

    internal class NpcInteraction
    {
        public HashSet<string> HitPlayers { get; set; } = new HashSet<string>();
        public Dictionary<string, int> DamageByPlayers { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, DateTime> HitTimes { get; set; } = new Dictionary<string, DateTime>();
    }
}