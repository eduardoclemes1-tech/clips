using System;
using System.Collections.Generic;
using System.IO;
using Clips.Models;
using Microsoft.Data.Sqlite;

namespace Clips.Services;

public sealed class StorageService : IDisposable
{
    private readonly string _dbPath;
    private readonly string _imagesDir;
    private readonly string _connectionString;
    private readonly object _sync = new();

    public string ImagesDir => _imagesDir;

    public StorageService(string baseDir)
    {
        Directory.CreateDirectory(baseDir);
        _imagesDir = Path.Combine(baseDir, "images");
        Directory.CreateDirectory(_imagesDir);
        _dbPath = Path.Combine(baseDir, "clips.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    private void InitializeSchema()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;

                CREATE TABLE IF NOT EXISTS clips (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    type INTEGER NOT NULL,
                    content TEXT NOT NULL,
                    preview_text TEXT NOT NULL,
                    image_path TEXT NOT NULL DEFAULT '',
                    image_width INTEGER NOT NULL DEFAULT 0,
                    image_height INTEGER NOT NULL DEFAULT 0,
                    color_hex TEXT NOT NULL DEFAULT '',
                    content_hash TEXT NOT NULL UNIQUE,
                    source_app_name TEXT NOT NULL DEFAULT '',
                    source_exe_path TEXT NOT NULL DEFAULT '',
                    is_pinned INTEGER NOT NULL DEFAULT 0,
                    snippet_title TEXT NOT NULL DEFAULT '',
                    created_at_utc TEXT NOT NULL,
                    last_used_at_utc TEXT NOT NULL,
                    use_count INTEGER NOT NULL DEFAULT 1
                );

                CREATE INDEX IF NOT EXISTS idx_clips_last_used ON clips(last_used_at_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_clips_pinned ON clips(is_pinned DESC, last_used_at_utc DESC);
                CREATE INDEX IF NOT EXISTS idx_clips_type ON clips(type, last_used_at_utc DESC);
            ";
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public ClipItem UpsertClip(ClipItem item, int maxHistoryItems)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            string nowIso = DateTime.UtcNow.ToString("O");

            // Verifica duplicata por hash SHA-256: se já existe, sobe pro topo
            using (var find = conn.CreateCommand())
            {
                find.CommandText = "SELECT id, image_path, is_pinned, snippet_title, use_count FROM clips WHERE content_hash = $hash LIMIT 1;";
                find.Parameters.AddWithValue("$hash", item.ContentHash);

                using var reader = find.ExecuteReader();
                if (reader.Read())
                {
                    long existingId = reader.GetInt64(0);
                    string existingImagePath = reader.GetString(1);
                    bool existingPinned = reader.GetInt32(2) != 0;
                    string existingTitle = reader.GetString(3);
                    int existingCount = reader.GetInt32(4);
                    reader.Close();

                    using var upd = conn.CreateCommand();
                    upd.CommandText = @"
                        UPDATE clips
                        SET last_used_at_utc = $now,
                            use_count = use_count + 1,
                            source_app_name = CASE WHEN $app <> '' THEN $app ELSE source_app_name END,
                            source_exe_path = CASE WHEN $exe <> '' THEN $exe ELSE source_exe_path END
                        WHERE id = $id;";
                    upd.Parameters.AddWithValue("$now", nowIso);
                    upd.Parameters.AddWithValue("$app", item.SourceAppName);
                    upd.Parameters.AddWithValue("$exe", item.SourceExePath);
                    upd.Parameters.AddWithValue("$id", existingId);
                    upd.ExecuteNonQuery();

                    item.Id = existingId;
                    item.ImagePath = string.IsNullOrEmpty(existingImagePath) ? item.ImagePath : existingImagePath;
                    item.IsPinned = existingPinned;
                    item.SnippetTitle = existingTitle;
                    item.UseCount = existingCount + 1;
                    item.LastUsedAtUtc = DateTime.UtcNow;
                    return item;
                }
            }

            using (var ins = conn.CreateCommand())
            {
                ins.CommandText = @"
                    INSERT INTO clips (
                        type, content, preview_text, image_path, image_width, image_height,
                        color_hex, content_hash, source_app_name, source_exe_path,
                        is_pinned, snippet_title, created_at_utc, last_used_at_utc, use_count
                    ) VALUES (
                        $type, $content, $preview, $imgPath, $imgW, $imgH,
                        $colorHex, $hash, $app, $exe,
                        $pinned, $title, $created, $lastUsed, $useCount
                    );
                    SELECT last_insert_rowid();";
                ins.Parameters.AddWithValue("$type", (int)item.Type);
                ins.Parameters.AddWithValue("$content", item.Content);
                ins.Parameters.AddWithValue("$preview", item.PreviewText);
                ins.Parameters.AddWithValue("$imgPath", item.ImagePath);
                ins.Parameters.AddWithValue("$imgW", item.ImageWidth);
                ins.Parameters.AddWithValue("$imgH", item.ImageHeight);
                ins.Parameters.AddWithValue("$colorHex", item.ColorHex);
                ins.Parameters.AddWithValue("$hash", item.ContentHash);
                ins.Parameters.AddWithValue("$app", item.SourceAppName);
                ins.Parameters.AddWithValue("$exe", item.SourceExePath);
                ins.Parameters.AddWithValue("$pinned", item.IsPinned ? 1 : 0);
                ins.Parameters.AddWithValue("$title", item.SnippetTitle);
                ins.Parameters.AddWithValue("$created", nowIso);
                ins.Parameters.AddWithValue("$lastUsed", nowIso);
                ins.Parameters.AddWithValue("$useCount", Math.Max(1, item.UseCount));

                object? idObj = ins.ExecuteScalar();
                item.Id = idObj is long idVal ? idVal : Convert.ToInt64(idObj ?? 0L);
            }

            PruneHistoryInternal(conn, maxHistoryItems);
            return item;
        }
    }

    public List<ClipItem> QueryClips(string? search, string filterTab, int limit = 120)
    {
        var list = new List<ClipItem>();
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();

            var conditions = new List<string>();
            switch ((filterTab ?? "all").ToLowerInvariant())
            {
                case "pinned":
                    conditions.Add("is_pinned = 1");
                    break;
                case "images":
                    conditions.Add($"type = {(int)ClipType.Image}");
                    break;
                case "links":
                    conditions.Add($"type = {(int)ClipType.Link}");
                    break;
                case "colors":
                    conditions.Add($"type = {(int)ClipType.Color}");
                    break;
                case "code":
                    conditions.Add($"type = {(int)ClipType.Code}");
                    break;
            }

            string cleanSearch = (search ?? "").Trim();
            if (!string.IsNullOrEmpty(cleanSearch))
            {
                conditions.Add(@"(
                    content LIKE $q COLLATE NOCASE
                    OR preview_text LIKE $q COLLATE NOCASE
                    OR snippet_title LIKE $q COLLATE NOCASE
                    OR source_app_name LIKE $q COLLATE NOCASE
                    OR color_hex LIKE $q COLLATE NOCASE
                )");
                cmd.Parameters.AddWithValue("$q", $"%{cleanSearch}%");
            }

            string whereClause = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : "";
            string orderBy = filterTab.Equals("pinned", StringComparison.OrdinalIgnoreCase)
                ? "ORDER BY last_used_at_utc DESC"
                : "ORDER BY last_used_at_utc DESC";

            cmd.CommandText = $@"
                SELECT id, type, content, preview_text, image_path, image_width, image_height,
                       color_hex, content_hash, source_app_name, source_exe_path,
                       is_pinned, snippet_title, created_at_utc, last_used_at_utc, use_count
                FROM clips
                {whereClause}
                {orderBy}
                LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 10, 500));

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadItem(reader));
            }
        }
        return list;
    }

    public ClipItem? GetLatestTextClip()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
                SELECT id, type, content, preview_text, image_path, image_width, image_height,
                       color_hex, content_hash, source_app_name, source_exe_path,
                       is_pinned, snippet_title, created_at_utc, last_used_at_utc, use_count
                FROM clips
                WHERE type <> {(int)ClipType.Image}
                ORDER BY last_used_at_utc DESC
                LIMIT 1;";
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? ReadItem(reader) : null;
        }
    }

    public void TouchUsed(long id)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE clips SET last_used_at_utc = $now, use_count = use_count + 1 WHERE id = $id;";
            cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public bool TogglePin(long id)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var get = conn.CreateCommand();
            get.CommandText = "SELECT is_pinned FROM clips WHERE id = $id;";
            get.Parameters.AddWithValue("$id", id);
            object? obj = get.ExecuteScalar();
            if (obj == null) return false;

            bool newPinned = Convert.ToInt32(obj) == 0;
            using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE clips SET is_pinned = $pinned WHERE id = $id;";
            upd.Parameters.AddWithValue("$pinned", newPinned ? 1 : 0);
            upd.Parameters.AddWithValue("$id", id);
            upd.ExecuteNonQuery();
            return newPinned;
        }
    }

    public void DeleteClip(long id)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            string? imgPath = null;

            using (var get = conn.CreateCommand())
            {
                get.CommandText = "SELECT image_path FROM clips WHERE id = $id;";
                get.Parameters.AddWithValue("$id", id);
                imgPath = get.ExecuteScalar() as string;
            }

            using (var del = conn.CreateCommand())
            {
                del.CommandText = "DELETE FROM clips WHERE id = $id;";
                del.Parameters.AddWithValue("$id", id);
                del.ExecuteNonQuery();
            }

            TryDeleteImageFile(imgPath);
        }
    }

    public int ClearHistory(bool keepPinned = true)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            var imagesToDelete = new List<string>();

            using (var sel = conn.CreateCommand())
            {
                sel.CommandText = keepPinned
                    ? "SELECT image_path FROM clips WHERE is_pinned = 0 AND image_path <> '';"
                    : "SELECT image_path FROM clips WHERE image_path <> '';";
                using var reader = sel.ExecuteReader();
                while (reader.Read())
                {
                    imagesToDelete.Add(reader.GetString(0));
                }
            }

            int removed;
            using (var del = conn.CreateCommand())
            {
                del.CommandText = keepPinned
                    ? "DELETE FROM clips WHERE is_pinned = 0;"
                    : "DELETE FROM clips;";
                removed = del.ExecuteNonQuery();
            }

            foreach (string path in imagesToDelete)
            {
                TryDeleteImageFile(path);
            }

            return removed;
        }
    }

    public (int Total, int Pinned) GetCounts()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*), COALESCE(SUM(CASE WHEN is_pinned = 1 THEN 1 ELSE 0 END), 0) FROM clips;";
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return (reader.GetInt32(0), reader.GetInt32(1));
            }
            return (0, 0);
        }
    }

    private void PruneHistoryInternal(SqliteConnection conn, int maxHistoryItems)
    {
        int limit = Math.Clamp(maxHistoryItems, 50, 2000);
        var toDeleteImages = new List<string>();
        var toDeleteIds = new List<long>();

        using (var sel = conn.CreateCommand())
        {
            sel.CommandText = @"
                SELECT id, image_path
                FROM clips
                WHERE is_pinned = 0
                ORDER BY last_used_at_utc DESC
                LIMIT -1 OFFSET $offset;";
            sel.Parameters.AddWithValue("$offset", limit);
            using var reader = sel.ExecuteReader();
            while (reader.Read())
            {
                toDeleteIds.Add(reader.GetInt64(0));
                string img = reader.GetString(1);
                if (!string.IsNullOrEmpty(img)) toDeleteImages.Add(img);
            }
        }

        if (toDeleteIds.Count == 0) return;

        using var tx = conn.BeginTransaction();
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM clips WHERE id = $id;";
            var pId = del.CreateParameter();
            pId.ParameterName = "$id";
            del.Parameters.Add(pId);

            foreach (long id in toDeleteIds)
            {
                pId.Value = id;
                del.ExecuteNonQuery();
            }
        }
        tx.Commit();

        foreach (string path in toDeleteImages)
        {
            TryDeleteImageFile(path);
        }
    }

    private static ClipItem ReadItem(SqliteDataReader r)
    {
        DateTime.TryParse(r.GetString(13), out var created);
        DateTime.TryParse(r.GetString(14), out var lastUsed);

        return new ClipItem
        {
            Id = r.GetInt64(0),
            Type = (ClipType)r.GetInt32(1),
            Content = r.GetString(2),
            PreviewText = r.GetString(3),
            ImagePath = r.GetString(4),
            ImageWidth = r.GetInt32(5),
            ImageHeight = r.GetInt32(6),
            ColorHex = r.GetString(7),
            ContentHash = r.GetString(8),
            SourceAppName = r.GetString(9),
            SourceExePath = r.GetString(10),
            IsPinned = r.GetInt32(11) != 0,
            SnippetTitle = r.GetString(12),
            CreatedAtUtc = created == default ? DateTime.UtcNow : created.ToUniversalTime(),
            LastUsedAtUtc = lastUsed == default ? DateTime.UtcNow : lastUsed.ToUniversalTime(),
            UseCount = r.GetInt32(15)
        };
    }

    private static void TryDeleteImageFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
