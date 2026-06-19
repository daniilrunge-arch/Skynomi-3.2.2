using Microsoft.Data.Sqlite;
using MySql.Data.MySqlClient;
using System.Data;
using TShockAPI;
using TShockAPI.DB;

namespace Skynomi.Database
{
    public class Database
    {
        public static IDbConnection _connection = null!;
        public static string _databaseType = "sqlite";
        private static Config _config = null!;
        private static bool _isFallback;

        public void InitializeDatabase()
        {
            _config = Config.Read();
            _databaseType = _config.databaseType.ToLower();

            if (_databaseType == "mysql")
            {
                try
                {
                    Utils.Log.Info($"Connecting to MySQL database...");
                    string mysqlHost = _config.MySqlHost.Contains(":") ? _config.MySqlHost.Split(':')[0] : _config.MySqlHost;
                    string mysqlPort = _config.MySqlHost.Contains(":") ? _config.MySqlHost.Split(':')[1] : "3306";
                    string connectionString = $"Server={mysqlHost};Port={mysqlPort};Database={_config.MySqlDbName};User={_config.MySqlUsername};Password={_config.MySqlPassword};Connection Timeout=30;Default Command Timeout=60;Allow User Variables=true;";

                    var mysqlConn = new MySqlConnection(connectionString);
                    mysqlConn.Open();
                    _connection = mysqlConn;
                    
                    Utils.Log.Info($"Connected to MySQL database.");
                    CreateTables();
                }
                catch (Exception ex)
                {
                    Utils.Log.Error($"Failed to connect to MySQL database: {ex}");
                    _isFallback = true;
                    _databaseType = "sqlite";
                    InitializeSqlite();
                }
            }
            else
            {
                InitializeSqlite();
                _databaseType = "sqlite";
            }

            CacheManager.StopAutoSave();
            CacheManager.AutoSave(_config.autoSaveInterval);
            Utils.Log.Info("AutoSave enabled.");
        }

        private void InitializeSqlite()
        {
            try
            {
                string dbPath = Path.Combine(TShock.SavePath, _config.databasePath);
                var sqliteConn = new SqliteConnection($"Data Source={dbPath}");
                sqliteConn.Open();
                _connection = sqliteConn;
                CreateTables();
            }
            catch (Exception ex)
            {
                Utils.Log.Error($"Failed to connect to SQLite database: {ex}");
            }
        }

        private void CreateTables()
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = _databaseType == "mysql" ?
                @"CREATE TABLE IF NOT EXISTS Accounts (
                    Id INT AUTO_INCREMENT PRIMARY KEY,
                    Username VARCHAR(255) UNIQUE NOT NULL,
                    Balance BIGINT NOT NULL DEFAULT 0
                )" :
                @"CREATE TABLE IF NOT EXISTS Accounts (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Username TEXT UNIQUE NOT NULL,
                    Balance BIGINT NOT NULL DEFAULT 0
                )";

            cmd.ExecuteNonQuery();
        }

        public static void Close()
        {
            // Исправлена неоднозначность ConnectionState -> System.Data.ConnectionState
            if (_connection != null && _connection.State != System.Data.ConnectionState.Closed)
            {
                _connection.Close();
                _connection.Dispose();
            }
        }

        public static void PostInitialize()
        {
            if (_config.databaseType != "sqlite" && _config.databaseType != "mysql")
            {
                Utils.Log.Warn(Utils.Messages.UnsupportedDatabaseType);
                _isFallback = true;
            }

            if (_isFallback)
            {
                Utils.Log.Info(Utils.Messages.FallBack);
                _databaseType = "sqlite";
            }

            if (TShock.Config.Settings.StorageType.ToLower() != _databaseType.ToLower())
            {
                Utils.Log.Warn(Utils.Messages.DifferenctDatabaseType);
            }
        }

        public IDbCommand CreateCommand()
        {
            // Исправлена неоднозначность ConnectionState -> System.Data.ConnectionState
            if (_connection.State == System.Data.ConnectionState.Closed)
            {
                try
                {
                    _connection.Open();
                }
                catch (Exception ex)
                {
                    Utils.Log.Error($"Failed to reopen database. Is it running?");
                    Utils.Log.Error(ex.ToString());
                    throw new InvalidOperationException($"{Utils.Messages.Name} Fatal error occurred. Unable to proceed.");
                }
            }
            return _connection.CreateCommand();
        }

        public void CreatePlayer(string username)
        {
            var cache = CacheManager.Cache.GetCache<long>("Balance");
            if (cache != null && !cache.TryGetValue(username, out _))
            {
                cache.Update(username, 0);
            }
        }

        public void BalanceInitialize()
        {
            var balance = CacheManager.Cache.GetCache<long>("Balance");
            if (balance == null) return;

            balance.MysqlQuery = "SELECT Username AS 'Key', Balance AS 'Value' FROM Accounts";
            balance.SqliteQuery = balance.MysqlQuery;
            balance.SaveMysqlQuery = "INSERT INTO Accounts (Username, Balance) VALUES (@key, @value) ON DUPLICATE KEY UPDATE Balance = @value";
            balance.SaveSqliteQuery = @"INSERT INTO Accounts (Username, Balance) VALUES (@key, @value) ON CONFLICT(Username) DO UPDATE SET Balance = @value";
            balance.Init();
        }

        public long GetBalance(string username)
        {
            var cache = CacheManager.Cache.GetCache<long>("Balance");
            return cache != null ? cache.GetValue(username) : 0;
        }

        public void AddBalance(string username, long amount)
        {
            long balance = GetBalance(username);
            CacheManager.Cache.GetCache<long>("Balance")?.Update(username, balance + amount);
        }

        public void RemoveBalance(string username, long amount)
        {
            long balance = GetBalance(username);
            CacheManager.Cache.GetCache<long>("Balance")?.Update(username, balance - amount);
        }

        public dynamic CustomVoid(string query, object? param = null, bool output = false)
        {
            using var cmd = CreateCommand();
            cmd.CommandText = query;
            if (param != null)
            {
                var properties = param.GetType().GetProperties();
                foreach (var property in properties)
                {
                    cmd.AddParameter($"@{property.Name}", property.GetValue(param));
                }
            }

            if (output)
            {
                var resultList = new List<Dictionary<string, object>>();
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var row = new Dictionary<string, object>();
                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        row[reader.GetName(i)] = reader.IsDBNull(i) ? null! : reader.GetValue(i);
                    }
                    resultList.Add(row);
                }
                return resultList;
            }
            else
            {
                cmd.ExecuteNonQuery();
                return new List<Dictionary<string, object>>();
            }
        }
    }
}