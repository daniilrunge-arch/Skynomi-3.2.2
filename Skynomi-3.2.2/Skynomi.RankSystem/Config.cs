using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TShockAPI;

namespace Skynomi.RankSystem
{
    public class Config
    {
        [JsonProperty("Use Parent for Rank")]
        public bool UseParent { get; set; } = true;

        [JsonProperty("Announce Rank Up")]
        public bool AnnounceRankUp { get; set; } = true;

        [JsonProperty("Enable Rank Down")]
        public bool EnableBlankDown { get; set; } = true;

        [JsonProperty("Ranks")]
        public Dictionary<string, Rank> Ranks { get; set; } = new Dictionary<string, Rank>();

        public static Config Read()
        {
            string directoryPath = Path.Combine(TShock.SavePath, "Skynomi");
            string configPath = Path.Combine(directoryPath, "Rank.json");
            Directory.CreateDirectory(directoryPath);

            try
            {
                if (!File.Exists(configPath))
                {
                    var defaultConfig = new Config().GetDefaultConfig();
                    File.WriteAllText(configPath, JsonConvert.SerializeObject(defaultConfig, Formatting.Indented));
                    return defaultConfig;
                }
                
                var config = JsonConvert.DeserializeObject<Config>(File.ReadAllText(configPath)) ?? new Config();
                return config;
            }
            catch (Exception ex)
            {
                TShock.Log.Error($"[RankSystem] Ошибка чтения конфига: {ex}");
                return new Config();
            }
        }

        private Config GetDefaultConfig()
        {
            var config = new Config
            {
                UseParent = true,
                AnnounceRankUp = true,
                EnableBlankDown = true,
                Ranks = new Dictionary<string, Rank>()
            };

            // Лимит изменён на 100 рангов
            int totalDefaultRanks = 100; 

            for (int i = 1; i <= totalDefaultRanks; i++)
            {
                // Градиент цветов по уровням
                int[] color;
                if (i <= 40) color = new[] { 50, 220, 50 };        // 1-40: Зелёный
                else if (i <= 80) color = new[] { 50, 150, 255 };   // 41-80: Синий
                else color = new[] { 180, 50, 255 };                // 81-100: Фиолетовый (Последние ранги)

                config.Ranks[$"Rank{i}"] = new Rank
                {
                    Prefix = $"[Уровень {i}] ", // Обрати внимание на пробел внутри кавычек для отступа
                    Suffix = "",
                    ChatColor = color,
                    Cost = i * i * 150, // Прогрессивная цена повышения
                    Permission = $"skynomi.rank.kit{i}",
                    Rewards = new Dictionary<string, int>
                    {
                        { "29", 1 + (i / 10) },   // 1. Жизненный кристалл
                        { "109", 1 + (i / 20) },  // 2. Кристалл маны
                        { "72", 10 + i },         // 3. Серебряная монета
                        { "9", 20 + (i * 2) }     // 4. Дерево (Ровно 4 награды)
                    },
                    RestrictedItems = new List<int>()
                };
            }

            return config;
        }

        public class Rank
        {
            [JsonProperty("Prefix")]
            public string Prefix { get; set; } = string.Empty;

            [JsonProperty("Suffix")]
            public string Suffix { get; set; } = string.Empty;

            [JsonProperty("Chat Color")]
            public int[] ChatColor { get; set; } = Array.Empty<int>();

            [JsonProperty("Cost")]
            public long Cost { get; set; }

            [JsonProperty("Permission")]
            public string Permission { get; set; } = string.Empty;

            [JsonProperty("Reward")]
            public Dictionary<string, int> Rewards { get; set; } = new();

            [JsonProperty("Restricted Items")]
            public List<int> RestrictedItems { get; set; } = new();
        }
    }
}