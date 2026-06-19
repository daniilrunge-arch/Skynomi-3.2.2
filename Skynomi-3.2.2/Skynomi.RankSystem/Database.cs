using System;

namespace Skynomi.RankSystem
{
    public class Database
    {
        private static Skynomi.Database.Database db = null!;
        private static readonly string _databaseType = Skynomi.Database.Database._databaseType;

        public static void Initialize()
        {
            db = new Skynomi.Database.Database();

            using (var cmd = db.CreateCommand())
            {
                if (_databaseType == "mysql")
                {
                    cmd.CommandText = @"
                        CREATE TABLE IF NOT EXISTS Ranks (
                            Id INT AUTO_INCREMENT PRIMARY KEY,
                            Username VARCHAR(255) UNIQUE NOT NULL,
                            Rank VARCHAR(255) NOT NULL DEFAULT 'Rank1',
                            HighestRank VARCHAR(255) NOT NULL DEFAULT 'Rank1'
                        );";
                    cmd.ExecuteNonQuery();
                }
                else if (_databaseType == "sqlite")
                {
                    cmd.CommandText = @"
                        CREATE TABLE IF NOT EXISTS Ranks (
                            Id INTEGER PRIMARY KEY AUTOINCREMENT,
                            Username TEXT UNIQUE NOT NULL,
                            Rank TEXT NOT NULL DEFAULT 'Rank1',
                            HighestRank TEXT NOT NULL DEFAULT 'Rank1'
                        );";
                    cmd.ExecuteNonQuery();
                }
            }

            RankInitialize();
        }

        public static void CreatePlayer(string username)
        {
            var cache = Skynomi.Database.CacheManager.Cache.GetCache<TRank>("Ranks");
            if (!cache.TryGetValue(username, out _))
            {
                cache.Update(username, new TRank { Rank = "Rank1", HighestRank = "Rank1" });
            }
        }

        public class TRank
        {
            public string Rank { get; set; } = "Rank1";
            public string HighestRank { get; set; } = "Rank1";
        }

        private static void RankInitialize()
        {
            var rankCache = Skynomi.Database.CacheManager.Cache.GetCache<TRank>("Ranks");
            
            rankCache.MysqlQuery = "SELECT Username AS 'Key', JSON_OBJECT('Rank', Rank, 'HighestRank', HighestRank) AS 'Value' FROM Ranks";
            rankCache.SqliteQuery = rankCache.MysqlQuery;
            
            rankCache.SaveMysqlQuery = "INSERT INTO Ranks (Username, Rank, HighestRank) VALUES (@key, @value_Rank, @value_HighestRank) ON DUPLICATE KEY UPDATE Rank = @value_Rank, HighestRank = @value_HighestRank";
            rankCache.SaveSqliteQuery = "INSERT INTO Ranks (Username, Rank, HighestRank) VALUES (@key, @value_Rank, @value_HighestRank) ON CONFLICT(Username) DO UPDATE SET Rank = @value_Rank, HighestRank = @value_HighestRank";

            rankCache.Init();
        }
    }
}