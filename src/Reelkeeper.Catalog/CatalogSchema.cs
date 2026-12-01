namespace Reelkeeper.Catalog;

/// <summary>
/// The catalog schema (SDD 5, PRAGMA user_version). Times: captured_at is LOCAL wall clock text
/// "yyyy-MM-ddTHH:mm:ss.fff" (sorts and slices by day); *_utc columns are UTC text with "Z".
/// Identity: UNIQUE(volume_id, rel_path) with rel_path case-folded (SDD 4.13).
/// item_keywords' key includes the source ('user' | 'trip:&lt;id&gt;'); readers de-duplicate.
/// </summary>
public static class CatalogSchema
{
    /// <summary>The newest schema this build knows; a catalog with a higher user_version is refused.</summary>
    public const int Version = 2;

    internal const string V1 = """
        CREATE TABLE clips (
          id INTEGER PRIMARY KEY,
          volume_id TEXT NOT NULL,
          rel_path TEXT NOT NULL,
          path TEXT NOT NULL,
          folder TEXT NOT NULL,
          name TEXT NOT NULL,
          file_size INTEGER NOT NULL,
          file_mtime_utc TEXT NOT NULL,
          fingerprint TEXT NOT NULL,
          status TEXT NOT NULL DEFAULT 'ok' CHECK (status IN ('ok','missing','offline','changed')),
          captured_at TEXT NOT NULL,
          captured_offset INTEGER,
          captured_src TEXT NOT NULL,
          captured_assumed INTEGER NOT NULL DEFAULT 0,
          duration_ms INTEGER NOT NULL,
          width INTEGER NOT NULL,
          height INTEGER NOT NULL,
          fps REAL NOT NULL,
          codec TEXT NOT NULL,
          camera_make TEXT,
          camera_model TEXT,
          lat REAL,
          lon REAL,
          poster_ms INTEGER,
          imported_at_utc TEXT NOT NULL,
          UNIQUE (volume_id, rel_path)
        );
        CREATE INDEX clips_captured ON clips (captured_at);
        CREATE INDEX clips_folder ON clips (folder);
        CREATE INDEX clips_fingerprint ON clips (fingerprint);
        CREATE INDEX clips_status ON clips (status);

        CREATE TABLE moments (
          id INTEGER PRIMARY KEY,
          clip_id INTEGER NOT NULL REFERENCES clips(id) ON DELETE CASCADE,
          start_ms INTEGER NOT NULL,
          end_ms INTEGER NOT NULL,
          created_at_utc TEXT NOT NULL,
          CHECK (start_ms >= 0 AND end_ms > start_ms)
        );
        CREATE INDEX moments_clip ON moments (clip_id);

        CREATE TABLE items (
          id INTEGER PRIMARY KEY,
          kind TEXT NOT NULL CHECK (kind IN ('clip','moment')),
          ref_id INTEGER NOT NULL,
          clip_id INTEGER NOT NULL REFERENCES clips(id) ON DELETE CASCADE,
          rating INTEGER NOT NULL DEFAULT 0 CHECK (rating BETWEEN 0 AND 5),
          flag INTEGER NOT NULL DEFAULT 0,
          label INTEGER NOT NULL DEFAULT 0,
          title TEXT,
          caption TEXT,
          UNIQUE (kind, ref_id)
        );
        CREATE INDEX items_clip ON items (clip_id);
        CREATE INDEX items_rating ON items (rating);
        CREATE INDEX items_flag ON items (flag);
        CREATE INDEX items_label ON items (label);

        CREATE TABLE keywords (
          id INTEGER PRIMARY KEY,
          parent_id INTEGER REFERENCES keywords(id) ON DELETE CASCADE,
          name TEXT NOT NULL
        );
        CREATE UNIQUE INDEX keywords_name ON keywords (IFNULL(parent_id, 0), name COLLATE NOCASE);

        CREATE TABLE item_keywords (
          item_id INTEGER NOT NULL REFERENCES items(id) ON DELETE CASCADE,
          keyword_id INTEGER NOT NULL REFERENCES keywords(id) ON DELETE CASCADE,
          source TEXT NOT NULL,
          assigned_at_utc TEXT NOT NULL,
          PRIMARY KEY (item_id, keyword_id, source)
        );
        CREATE INDEX item_keywords_keyword ON item_keywords (keyword_id);
        CREATE INDEX item_keywords_assigned ON item_keywords (assigned_at_utc);

        CREATE TABLE trips (
          id INTEGER PRIMARY KEY,
          name TEXT NOT NULL,
          status TEXT NOT NULL CHECK (status IN ('Proposed','Accepted','Dismissed')),
          start_at TEXT NOT NULL,
          end_at TEXT NOT NULL
        );
        CREATE TABLE trip_clips (
          trip_id INTEGER NOT NULL REFERENCES trips(id) ON DELETE CASCADE,
          clip_id INTEGER NOT NULL REFERENCES clips(id) ON DELETE CASCADE,
          PRIMARY KEY (trip_id, clip_id)
        );
        CREATE INDEX trip_clips_clip ON trip_clips (clip_id);

        CREATE TABLE collections (
          id INTEGER PRIMARY KEY,
          name TEXT NOT NULL,
          kind TEXT NOT NULL CHECK (kind IN ('manual','smart')),
          rule_json TEXT
        );
        CREATE TABLE collection_items (
          collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
          item_id INTEGER NOT NULL REFERENCES items(id) ON DELETE CASCADE,
          PRIMARY KEY (collection_id, item_id)
        );
        CREATE INDEX collection_items_item ON collection_items (item_id);

        -- FIND-F-001/003: titles, captions, keywords (full paths) and file names, one row per item.
        CREATE VIRTUAL TABLE search_fts USING fts5 (body, tokenize = 'unicode61 remove_diacritics 2');
        """;

    /// <summary>v2 (Peggy's review): the capture time the FILE says, kept apart from a user correction, so a
    /// re-import can always tell a different recording at a reused name (GoPro chapters run the same length).</summary>
    internal const string V2 = """
        ALTER TABLE clips ADD COLUMN file_captured_at TEXT;
        UPDATE clips SET file_captured_at = captured_at;
        """;
}
