using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using TShockAPI;
using TShockAPI.DB;

namespace Skynomi.Database
{
    public static class CacheManager
    {
        private static readonly Database db = new();
        private static readonly ConcurrentDictionary<string, object> _cache = new();
        private static readonly ConcurrentDictionary<string, object> _lastCache = new();
        public static CacheEntryManager Cache { get; } = new CacheEntryManager();
        private static CacheQueryManager QueryCache { get; } = new();
        private static TypeCacheManager TypeCache { get; } = new();
        private static ToDeleteManager ToRemove { get; } = new();
        private static readonly EventManager Events = new();

        public static IEnumerable<string> GetAllCacheKeys() => _cache.Keys;

        public class CacheEntryManager
        {
            public CacheEntry<T> GetCache<T>(string key)
            {
                if (!_cache.TryGetValue(key, out var existingValue) || existingValue is not ConcurrentDictionary<string, object> cacheDict)
                {
                    cacheDict = new ConcurrentDictionary<string, object>();
                    _cache[key] = cacheDict;
                }

                return new CacheEntry<T>(key);
            }
        }

        private class CacheQueryManager
        {
            private readonly ConcurrentDictionary<string, string> _queries = new();

            public string GetQuery(string cacheKey, string queryType)
            {
                return _queries.TryGetValue($"{cacheKey}_{queryType}", out var query) ? query : string.Empty;
            }

            public void SetQuery(string cacheKey, string queryType, string query)
            {
                _queries[$"{cacheKey}_{queryType}"] = query;
            }
        }

        private class TypeCacheManager
        {
            private readonly ConcurrentDictionary<string, Type> _type = new();
            public void SetType(string cacheKey, Type type)
            {
                if (_type.TryGetValue(cacheKey, out _)) return;
                _type[cacheKey] = type;
            }

            public Type? GetType(string cacheKey) => _type.GetValueOrDefault(cacheKey);
        }

        private class ToDeleteManager
        {
            private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _trm = new();

            public void Add(string key, string value, bool deleteMethod = true)
            {
                var trm = _trm.GetOrAdd(key, _ => new ConcurrentDictionary<string, byte>());

                if (deleteMethod)
                {
                    trm.TryAdd(value, 0);
                }
                else
                {
                    trm.TryRemove(value, out _);
                }
            }

            public List<string> Get(string key)
            {
                if (!_trm.TryGetValue(key, out var trm)) return new List<string>();
                return trm.Keys.ToList();
            }
        }

        public class EventManager
        {
            private readonly ConcurrentDictionary<string, EventList> _events = new();

            public EventList this[string key] => _events.GetOrAdd(key, _ => new EventList());

            public class EventList
            {
                public event Action<string, object?>? OnUpdate;
                public event Action<string, object?>? OnAdd;
                public event Action<string>? OnDelete;
                public event Action? OnClear;
                public event Action<string>? OnGet;

                public void InvokeUpdate(string key, object? value) => OnUpdate?.Invoke(key, value);
                public void InvokeAdd(string key, object? value) => OnAdd?.Invoke(key, value);
                public void InvokeDelete(string key) => OnDelete?.Invoke(key);
                public void InvokeClear() => OnClear?.Invoke();
                public void InvokeGet(string key) => OnGet?.Invoke(key);
            }
        }

        public class CacheEntry<T>
        {
            private readonly string _key;
            public EventManager.EventList Events { get; }

            public CacheEntry(string key)
            {
                _key = key;
                Events = CacheManager.Events[_key];
            }

            private ConcurrentDictionary<string, object> GetOrCreateCache()
            {
                if (!_cache.TryGetValue(_key, out var cachedValue) || cachedValue is not ConcurrentDictionary<string, object> cacheDict)
                {
                    cacheDict = new ConcurrentDictionary<string, object>();
                    _cache[_key] = cacheDict;
                }
                return cacheDict;
            }

            public void Update(string subKey, T value)
            {
                var cacheDict = GetOrCreateCache();
                bool isNewEntry = !cacheDict.ContainsKey(subKey);

                cacheDict[subKey] = value!;

                if (isNewEntry)
                    Events.InvokeAdd(subKey, value);
                else
                    Events.InvokeUpdate(subKey, value);
            }

            public void Modify(string key, Func<T, T> updater)
            {
                if (TryGetValue(key, out var existingValue))
                {
                    Update(key, updater(existingValue));
                }
            }

            public bool TryGetValue(string subKey, out T value)
            {
                var cacheDict = GetOrCreateCache();
                if (cacheDict.TryGetValue(subKey, out var obj) && obj is T typedValue)
                {
                    Events.InvokeGet(subKey);
                    value = typedValue;
                    return true;
                }
                value = default!;
                return false;
            }

            public T? GetValue(string subKey)
            {
                return GetOrCreateCache().TryGetValue(subKey, out var value) && value is T typedValue ? typedValue : default;
            }

            public T?[] GetAllValues()
            {
                return GetOrCreateCache()
                    .Select(x => x.Value)
                    .Select(v =>
                    {
                        if (v is T tValue)
                            return tValue;

                        if (v is string json)
                        {
                            try
                            {
                                return typeof(T).IsPrimitiveOrString() ? (T)(object)json : JsonConvert.DeserializeObject<T>(json);
                            }
                            catch
                            {
                                Skynomi.Utils.Log.Error($"Failed to deserialize JSON: {json}");
                                return default;
                            }
                        }

                        return default;
                    })
                    .Where(v => v != null)
                    .ToArray();
            }

            public string[] GetAllKeys()
            {
                return GetOrCreateCache().Keys.OfType<string>().ToArray();
            }

            public bool DeleteValue(string subKey)
            {
                if (!TryGetValue(subKey, out _)) return false;

                bool status = GetOrCreateCache().TryRemove(subKey, out _);

                ToRemove.Add(_key, subKey);

                if (_lastCache.TryGetValue(_key, out var lastCacheObj) && lastCacheObj is ConcurrentDictionary<string, object> lastCacheDict)
                {
                    lastCacheDict.TryRemove(subKey, out _);
                }

                if (status) Events.InvokeDelete(subKey);

                return status;
            }

            public void Clear()
            {
                Events.InvokeClear();
                GetOrCreateCache().Clear();
            }

            public string MysqlQuery { get => QueryCache.GetQuery(_key, "MysqlQuery"); set => QueryCache.SetQuery(_key, "MysqlQuery", value); }
            public string SqliteQuery { get => QueryCache.GetQuery(_key, "SqliteQuery"); set => QueryCache.SetQuery(_key, "SqliteQuery", value); }
            public string SaveMysqlQuery { get => QueryCache.GetQuery(_key, "SaveMysqlQuery"); set => QueryCache.SetQuery(_key, "SaveMysqlQuery", value); }
            public string SaveSqliteQuery { get => QueryCache.GetQuery(_key, "SaveSqliteQuery"); set => QueryCache.SetQuery(_key, "SaveSqliteQuery", value); }

            public bool Init()
            {
                try
                {
                    Skynomi.Utils.Log.General("Initializing " + _key + " cache...");

                    TypeCache.SetType(_key, typeof(T));
                    Type? t = TypeCache.GetType(_key);

                    if (t == null) return false;

                    string query = QueryCache.GetQuery(_key, Database._databaseType == "sqlite" ? "SqliteQuery" : "MysqlQuery");

                    if (string.IsNullOrEmpty(query))
                    {
                        Skynomi.Utils.Log.Error("No init query set");
                        return false;
                    }

                    var result = db.CustomVoid(query, output: true);

                    GetOrCreateCache().Clear();

                    foreach (var row in result)
                    {
                        string? rowKey = row["Key"]?.ToString();
                        if (string.IsNullOrEmpty(rowKey)) continue;

                        object? rowValue = row["Value"];
                        object? value = t.IsPrimitiveOrString() 
                            ? (rowValue != null ? Convert.ChangeType(rowValue, t) : null) 
                            : (rowValue != null ? JsonConvert.DeserializeObject(rowValue.ToString()!, t) : null);

                        if (value != null)
                        {
                            GetOrCreateCache()[rowKey] = value;
                        }
                    }

                    var deepCopy = ((ConcurrentDictionary<string, object>)_cache[_key])
                        .ToDictionary(
                            entry => entry.Key, 
                            entry => entry.Value == null ? null! : (entry.Value.GetType().IsPrimitive || entry.Value is string || entry.Value is decimal
                                ? entry.Value
                                : JsonConvert.DeserializeObject(JsonConvert.SerializeObject(entry.Value), entry.Value.GetType()))!
                        );

#pragma warning disable CS8620
                    _lastCache[_key] = new ConcurrentDictionary<string, object>(deepCopy);
#pragma warning restore CS8620

                    return true;
                }
                catch (Exception ex)
                {
                    Skynomi.Utils.Log.Error($"Failed to init cache {_key}: {ex.Message}");
                    return false;
                }
            }

            public bool Reload(bool save = false)
            {
                try
                {
                    if (save) Save();
                    return Init();
                }
                catch (Exception ex)
                {
                    Skynomi.Utils.Log.Error($"Failed to reload cache: {ex.Message}");
                    return false;
                }
            }

            public bool Save()
            {
                try
                {
                    string query = QueryCache.GetQuery(_key, Database._databaseType == "sqlite" ? "SaveSqliteQuery" : "SaveMysqlQuery");

                    if (string.IsNullOrEmpty(query))
                    {
                        Skynomi.Utils.Log.Error($"No save query set for {_key}");
                        return false;
                    }

                    var cacheDict = GetOrCreateCache();

                    if (!_lastCache.TryGetValue(_key, out var lastCacheObj) || lastCacheObj is not ConcurrentDictionary<string, object> lastCacheDict)
                    {
                        lastCacheDict = new ConcurrentDictionary<string, object>();
                        _lastCache[_key] = lastCacheDict;
                    }

                    saveToFile();

                    bool toSave = false;
                    foreach (var kvp in cacheDict) 
                    { 
                        if (!lastCacheDict.TryGetValue(kvp.Key, out var lastValue) || !ReflectionHelper.AreObjectsEqual(lastValue, kvp.Value)) 
                        { 
                            toSave = true; 
                            break; 
                        } 
                    }

                    if (ToRemove.Get(_key).Any()) toSave = true;
                    if (!toSave) return true;

                    Skynomi.Utils.Log.General("Saving " + _key + "...");

                    var con = Database._connection;
                    DbConnection? database = Database._databaseType == "sqlite"
                        ? con as Microsoft.Data.Sqlite.SqliteConnection
                        : con as MySql.Data.MySqlClient.MySqlConnection;

                    database?.Close();
                    database?.Open();

                    using var transaction = database?.BeginTransaction();
                    try
                    {
                        using (var cmd = database?.CreateCommand())
                        {
                            if (cmd != null)
                            {
                                cmd.Transaction = transaction;

                                foreach (string key in ToRemove.Get(_key))
                                {
                                    string aquery = QueryCache.GetQuery(_key, Database._databaseType == "sqlite" ? "SqliteQuery" : "MysqlQuery");
                                    var match = Regex.Match(aquery, @"FROM\s+([\w\d_]+)", RegexOptions.IgnoreCase);
                                    string table = match.Groups[1].Value;
                                    var bmatch = Regex.Match(aquery, @"([\w]+)\s+AS\s+'Key'", RegexOptions.IgnoreCase);
                                    string keyColumn = bmatch.Success ? bmatch.Groups[1].Value : "key";

                                    cmd.CommandText = "DELETE FROM " + table + " WHERE " + keyColumn + " = @key";
                                    cmd.Parameters.Clear();
                                    cmd.AddParameter("@key", key);
                                    cmd.ExecuteNonQuery();

                                    ToRemove.Add(_key, key, false);
                                }

                                foreach (var kvp in cacheDict)
                                {
                                    if (!lastCacheDict.TryGetValue(kvp.Key, out var lastValue) || !ReflectionHelper.AreObjectsEqual(lastValue, kvp.Value))
                                    {
                                        cmd.CommandText = query;
                                        cmd.Parameters.Clear();
                                        cmd.AddParameter("@key", kvp.Key);

                                        Type? targetType = TypeCache.GetType(_key);
                                        if (targetType != null && targetType.IsPrimitiveOrString())
                                        {
                                            cmd.AddParameter("@value", kvp.Value);
                                        }
                                        else if (kvp.Value != null)
                                        {
                                            string[] exs = Array.Empty<string>();
                                            var matches = Regex.Matches(query, @"@value_([\w\d_]+)");
                                            foreach (Match match in matches)
                                            {
                                                if (exs.Contains(match.Value)) continue;
                                                exs = exs.Concat(new[] { match.Value }).ToArray();

                                                string propertyName = match.Groups[1].Value;
                                                object? propVal = ReflectionHelper.GetPropertyValue(kvp.Value, propertyName);
                                                cmd.AddParameter(match.Value, propVal ?? DBNull.Value);
                                            }
                                        }

                                        cmd.ExecuteNonQuery();
                                        // Добавлен символ '!', чтобы убрать warning CS8601
                                        lastCacheDict[kvp.Key] = kvp.Value!;
                                    }
                                }
                            }
                        }
                        transaction?.Commit();
                        database?.Close();
                    }
                    catch (Exception)
                    {
                        transaction?.Rollback();
                        database?.Close();
                        throw;
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Skynomi.Utils.Log.Error($"Failed to save cache {_key}: {ex}");
                    return false;
                }
            }

            private void saveToFile()
            {
                var toSaveCacheDict = GetOrCreateCache().ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

                string json = JsonConvert.SerializeObject(toSaveCacheDict, Formatting.Indented);
                string path = Path.Combine(TShock.SavePath, "Skynomi", "cache", _key);
                Directory.CreateDirectory(path);
                string filePath = Path.Combine(path, $"{DateTime.UtcNow:yyyy-MM-dd_HH-mm-ss}.json");
                File.WriteAllText(filePath, json);
            }
        }

        public static bool SaveAll()
        {
            try
            {
                foreach (var key in _cache.Keys)
                {
                    Type? type = TypeCache.GetType(key);
                    if (type == null) continue;

                    var getCacheMethod = typeof(CacheEntryManager)
                        .GetMethod("GetCache")
                        ?.MakeGenericMethod(type);
                    var cacheEntry = getCacheMethod?.Invoke(Cache, new object[] { key });
                    var saveMethod = cacheEntry?.GetType().GetMethod("Save");
                    saveMethod?.Invoke(cacheEntry, null);
                }
                return true;
            }
            catch (Exception ex)
            {
                Skynomi.Utils.Log.Error($"Failed to save all cache: {ex.Message}");
                return false;
            }
        }

        private static CancellationTokenSource? _autoSaveCancellationTokenSource;

        public static bool AutoSave(int intervalInSeconds)
        {
            StopAutoSave();
            _autoSaveCancellationTokenSource = new CancellationTokenSource();
            var token = _autoSaveCancellationTokenSource.Token;

            try
            {
                Task.Run(async () =>
                {
                    while (!token.IsCancellationRequested)
                    {
                        await Task.Delay(intervalInSeconds * 1000, token);
                        Skynomi.Utils.Log.General(Skynomi.Utils.Messages.CacheSaving);
                        SaveAll();
                        Skynomi.Utils.Log.Info(Skynomi.Utils.Messages.CacheSaved);
                    }
                }, token);
                return true;
            }
            catch (Exception ex)
            {
                Skynomi.Utils.Log.Error($"Failed to auto save cache: {ex.Message}");
                return false;
            }
        }

        public static void StopAutoSave()
        {
            _autoSaveCancellationTokenSource?.Cancel();
            _autoSaveCancellationTokenSource?.Dispose();
            _autoSaveCancellationTokenSource = null;
        }
    }

    public static class TypeExtensions
    {
        public static bool IsPrimitiveOrString(this Type type)
        {
            return type.IsPrimitive || type == typeof(string) || type == typeof(decimal);
        }
    }

    public static class ReflectionHelper
    {
        public static object? GetPropertyValue(object obj, string propertyName)
        {
            PropertyInfo? prop = obj.GetType().GetProperty(propertyName);
            return prop?.GetValue(obj, null);
        }

        public static bool AreObjectsEqual(object? obj1, object? obj2)
        {
            if (obj1 == null && obj2 == null) return true;
            if (obj1 == null || obj2 == null) return false;

            Type type = obj1.GetType();
            if (type != obj2.GetType()) return false;

            if (type.IsPrimitive || obj1 is string || obj1 is decimal)
            {
                return Equals(obj1, obj2);
            }

            foreach (var prop in type.GetProperties())
            {
                var val1 = prop.GetValue(obj1);
                var val2 = prop.GetValue(obj2);
                if (!AreObjectsEqual(val1, val2)) return false;
            }
            return true;
        }
    }
}