using System.IO;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Isolated candidate only. The original JSON is never modified.
namespace WelfareAudit.Desktop;

internal static class HistoryDatabase
{
    public static SqliteConnection Open(string path, bool create=false)
    {
        var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=path, Mode=create?SqliteOpenMode.ReadWriteCreate:SqliteOpenMode.ReadWrite, Pooling=false
        }.ToString());
        connection.Open();
        using var command=connection.CreateCommand();
        command.CommandText="PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;";
        command.ExecuteNonQuery();
        return connection;
    }
    public static string Hash(string path)
    {
        using var input=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    public static void Migrate(string source,string destination)
    {
        if(File.Exists(destination)||Directory.Exists(destination))throw new IOException("Destination already exists");
        string temp=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            // Hold a read-only handle during migration to prevent concurrent writes on Windows.
            using var input=File.OpenRead(source);
            string sourceHash=Convert.ToHexString(SHA256.HashData(input));input.Position=0;
            // JsonDocument's UTF-8 stream parser does not accept a BOM.
            if(input.ReadByte()!=0xef||input.ReadByte()!=0xbb||input.ReadByte()!=0xbf)input.Position=0;
            using var document=JsonDocument.Parse(input);
            var root=document.RootElement;
            if(root.GetProperty("Schema").GetInt32()!=1)throw new InvalidDataException("Unsupported schema");
            var history=root.GetProperty("History");
            if(history.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("History must be an array");
            using var buffer=new MemoryStream();
            using(var writer=new Utf8JsonWriter(buffer)){
                writer.WriteStartObject();
                foreach(var property in root.EnumerateObject())if(property.Name!="History")property.WriteTo(writer);
                writer.WriteEndObject();
            }
            string state=Encoding.UTF8.GetString(buffer.ToArray());
            using(var db=Open(temp,true))
            {
                using var tx=db.BeginTransaction();
                using var schema=db.CreateCommand();schema.Transaction=tx;
                schema.CommandText="""
                    CREATE TABLE metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                    CREATE TABLE current_state (id INTEGER PRIMARY KEY CHECK(id=1), payload TEXT NOT NULL);
                    CREATE TABLE history (id INTEGER PRIMARY KEY, month TEXT NOT NULL, payload TEXT NOT NULL);
                    CREATE INDEX history_month_id ON history(month,id DESC);
                    CREATE TABLE month_counts (month TEXT PRIMARY KEY, n INTEGER NOT NULL);
                    CREATE TRIGGER history_count AFTER INSERT ON history BEGIN
                      INSERT INTO month_counts(month,n) VALUES(new.month,1)
                      ON CONFLICT(month) DO UPDATE SET n=n+1;
                    END;
                    INSERT INTO metadata VALUES('schema','1');
                    INSERT INTO metadata VALUES('source_sha256',$hash);
                    INSERT INTO current_state VALUES(1,$state);
                    """;
                schema.CommandText+="""
                    
                    CREATE INDEX history_summary_month_id ON history(month,id DESC)
                    WHERE json_type(payload,'$.CalculationSummary')='text' OR
                        (coalesce(json_type(payload,'$.Changes'),'null')='null' AND substr(json_extract(payload,'$.Description'),1,6)='最低生活費 ');
                    """;
                schema.Parameters.AddWithValue("$hash",sourceHash);
                schema.Parameters.AddWithValue("$state",state);
                schema.ExecuteNonQuery();
                using var insert=db.CreateCommand();insert.Transaction=tx;
                insert.CommandText="INSERT INTO history(month,payload) VALUES($month,$payload)";
                var month=insert.Parameters.Add("$month",SqliteType.Text);
                var payload=insert.Parameters.Add("$payload",SqliteType.Text);
                insert.Prepare();
                foreach(var entry in history.EnumerateArray()){
                    month.Value=entry.GetProperty("Month").GetString()??throw new InvalidDataException("Missing month");
                    _=entry.GetProperty("Timestamp").GetString()??throw new InvalidDataException("Missing timestamp");
                    _=entry.GetProperty("Description").GetString()??throw new InvalidDataException("Missing description");
                    payload.Value=entry.GetRawText();insert.ExecuteNonQuery();
                }
                tx.Commit();
                using var check=db.CreateCommand();check.CommandText="PRAGMA quick_check";
                if((string?)check.ExecuteScalar()!="ok")throw new InvalidDataException("Candidate check failed");
                check.CommandText="SELECT count(*) FROM history";
                if((long)check.ExecuteScalar()! != history.GetArrayLength())throw new InvalidDataException("History count mismatch");
                // Verify every record, including duplicates and insertion order.
                check.CommandText="SELECT payload FROM history ORDER BY id";
                using var reader=check.ExecuteReader();
                foreach(var entry in history.EnumerateArray()){
                    if(!reader.Read()||reader.GetString(0)!=entry.GetRawText())throw new InvalidDataException("History payload mismatch");
                }
                if(reader.Read())throw new InvalidDataException("Unexpected history");
            }
            File.Move(temp,destination,false);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public static List<(long Id,string Payload)> ReadPage(SqliteConnection db,string month,long before=long.MaxValue)
    {
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT id,payload FROM history WHERE month=$month AND id<$before ORDER BY id DESC LIMIT 50";
        cmd.Parameters.AddWithValue("$month",month);cmd.Parameters.AddWithValue("$before",before);
        using var reader=cmd.ExecuteReader();
        var rows=new List<(long,string)>(50);
        while(reader.Read())rows.Add((reader.GetInt64(0),reader.GetString(1)));
        return rows;
    }
    public static void Save(SqliteConnection db,string state,string month,string entry,bool commit=true)
    {
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="UPDATE current_state SET payload=$state WHERE id=1; INSERT INTO history(month,payload) VALUES($month,$entry);";
        cmd.Parameters.AddWithValue("$state",state);cmd.Parameters.AddWithValue("$month",month);cmd.Parameters.AddWithValue("$entry",entry);
        cmd.ExecuteNonQuery();
        if(commit)tx.Commit();else tx.Rollback();
    }

    public const string FileName="welfare-state.sqlite3";
    public static void CreateEmpty(string destination)
    {
        string seed=destination+".seed-"+Guid.NewGuid().ToString("N")+".json";
        try
        {
            using(var stream=new FileStream(seed,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(stream,new LocalState());stream.Flush(true);}
            Migrate(seed,destination);
        }
        finally{if(File.Exists(seed))File.Delete(seed);}
    }

    public static (LocalState State,long Revision) Load(string path)
    {
        using var db=Open(path);
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT payload,coalesce((SELECT CAST(value AS INTEGER) FROM metadata WHERE key='revision'),0) FROM current_state WHERE id=1";
        using var reader=cmd.ExecuteReader();
        if(!reader.Read())throw new InvalidDataException("保存データがありません。");
        var state=JsonSerializer.Deserialize<LocalState>(reader.GetString(0))??throw new InvalidDataException("保存データが不正です。");
        return (state,reader.GetInt64(1));
    }
    public static int Count(string path,string month)
    {
        using var db=Open(path);
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT n FROM month_counts WHERE month=$month";
        cmd.Parameters.AddWithValue("$month",month);
        return Convert.ToInt32(cmd.ExecuteScalar()??0);
    }
    public static List<HistoryItem> Page(string path,string month,int skip,int limit)
    {
        using var db=Open(path);
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT payload FROM history WHERE month=$month ORDER BY id DESC LIMIT $limit OFFSET $skip";
        cmd.Parameters.AddWithValue("$month",month);cmd.Parameters.AddWithValue("$limit",limit);cmd.Parameters.AddWithValue("$skip",skip);
        using var reader=cmd.ExecuteReader();
        var rows=new List<HistoryItem>(limit);
        while(reader.Read())rows.Add(JsonSerializer.Deserialize<HistoryItem>(reader.GetString(0))??throw new InvalidDataException("履歴が不正です。"));
        return rows;
    }
    public static List<HistoryPreview> Previews(string path,string month,int skip,int limit)
    {
        using var db=Open(path);
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT id,json_extract(payload,'$.Timestamp'),
              substr(json_extract(payload,'$.Description'),1,$chars),
              length(json_extract(payload,'$.Description'))
            FROM history WHERE month=$month ORDER BY id DESC LIMIT $limit OFFSET $skip
            """;
        cmd.Parameters.AddWithValue("$month",month);
        cmd.Parameters.AddWithValue("$chars",Store.HistoryPreviewLimit);
        cmd.Parameters.AddWithValue("$limit",limit);cmd.Parameters.AddWithValue("$skip",skip);
        using var reader=cmd.ExecuteReader();
        var rows=new List<HistoryPreview>(limit);
        while(reader.Read())rows.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetString(2),reader.GetInt32(3)));
        return rows;
    }
    public static string Detail(string path,long id,string month,int offset)
    {
        using var db=Open(path);
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT substr(json_extract(payload,'$.Description'),$start,$limit) FROM history WHERE id=$id AND month=$month";
        cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$month",month);
        cmd.Parameters.AddWithValue("$start",offset+1);cmd.Parameters.AddWithValue("$limit",Store.HistoryDetailLimit);
        return cmd.ExecuteScalar() as string??throw new IOException("履歴が見つかりません。");
    }
    public static string? LastSummary(string path,string month)
    {
        using var db=Open(path);
        using var cmd=db.CreateCommand();
        cmd.CommandText="""
            SELECT coalesce(json_extract(payload,'$.CalculationSummary'),json_extract(payload,'$.Description'))
            FROM history WHERE month=$month AND
             (json_type(payload,'$.CalculationSummary')='text' OR
              (coalesce(json_type(payload,'$.Changes'),'null')='null' AND substr(json_extract(payload,'$.Description'),1,6)='最低生活費 '))
            ORDER BY id DESC LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$month",month);
        return cmd.ExecuteScalar() as string;
    }
    public static long SaveState(string path,LocalState state,long expectedRevision,Action? beforeCommit=null)
    {
        using var db=Open(path);
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        // Revision is independent of history count: a save with no history must also be detected.
        cmd.CommandText="SELECT value FROM metadata WHERE key='revision'";
        long revision=long.Parse((string?)cmd.ExecuteScalar()??"0",System.Globalization.CultureInfo.InvariantCulture);
        if(revision!=expectedRevision)throw new IOException("別の起動中のアプリによって保存データが変更されました。");
        var data=new LocalState{Schema=state.Schema,Settings=state.Settings,Months=state.Months,RateSnapshots=state.RateSnapshots,RateDefaultsMonth=state.RateDefaultsMonth,PendingEdit=state.PendingEdit};
        cmd.CommandText="""
            CREATE TABLE IF NOT EXISTS previous_state (id INTEGER PRIMARY KEY CHECK(id=1), payload TEXT NOT NULL, history_id INTEGER NOT NULL);
            INSERT OR REPLACE INTO previous_state SELECT 1,payload,(SELECT coalesce(max(id),0) FROM history) FROM current_state WHERE id=1;
            UPDATE current_state SET payload=$state WHERE id=1;
            INSERT OR REPLACE INTO metadata VALUES('revision',$revision);
            """;
        cmd.Parameters.AddWithValue("$state",JsonSerializer.Serialize(data));
        cmd.Parameters.AddWithValue("$revision",(revision+1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
        cmd.Parameters.Clear();cmd.CommandText="INSERT INTO history(month,payload) VALUES($month,$payload)";
        var month=cmd.Parameters.Add("$month",SqliteType.Text);
        var payload=cmd.Parameters.Add("$payload",SqliteType.Text);
        foreach(var entry in state.History){month.Value=entry.Month;payload.Value=JsonSerializer.Serialize(entry);cmd.ExecuteNonQuery();}
        // Internal test seam: the desktop never supplies a callback.
        beforeCommit?.Invoke();
        tx.Commit();
        return revision+1;
    }
    public static void CopyDatabase(string source,string destination)
    {
        if(File.Exists(destination)||Directory.Exists(destination))throw new IOException("バックアップ先が既に存在します。");
        using var from=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=source,Mode=SqliteOpenMode.ReadOnly,Pooling=false
        }.ToString());
        from.Open();
        using var to=Open(destination,true);
        from.BackupDatabase(to);
        using var check=to.CreateCommand();check.CommandText="PRAGMA quick_check";
        if((string?)check.ExecuteScalar()!="ok")throw new InvalidDataException("バックアップの整合性を確認できません。");
    }

    public static bool IsUneditedMigration(string path)
    {
        using var db=Open(path);
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT coalesce((SELECT CAST(value AS INTEGER) FROM metadata WHERE key='revision'),0)";
        return Convert.ToInt64(cmd.ExecuteScalar())==0;
    }
    // Operate ONLY on an isolated copy. The full current database is archived
    // separately by Store before restoring the previous state and history cutoff.
    public static void RestorePrevious(string candidate)
    {
        using var db=Open(candidate);
        using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='previous_state'";
        if(Convert.ToInt64(cmd.ExecuteScalar())!=1)throw new IOException("移行後の直前保存バックアップがありません。移行原本は保全されています。");
        cmd.CommandText="SELECT payload,history_id FROM previous_state WHERE id=1";
        string payload;long cutoff;
        using(var reader=cmd.ExecuteReader()){
            if(!reader.Read())throw new IOException("直前保存バックアップがありません。");
            payload=reader.GetString(0);cutoff=reader.GetInt64(1);
        }
        var state=JsonSerializer.Deserialize<LocalState>(payload)??throw new InvalidDataException("復元データが不正です。");
        if(state.Schema!=1||state.Settings is null||state.Months is null||state.RateSnapshots is null||state.History is null||state.RateDefaultsMonth is null)
            throw new InvalidDataException("復元データが不正です。");
        cmd.CommandText="SELECT coalesce(max(id),0) FROM history";
        if(cutoff<0||cutoff>Convert.ToInt64(cmd.ExecuteScalar()))throw new InvalidDataException("復元履歴の範囲が不正です。");
        cmd.CommandText="""
            UPDATE current_state SET payload=$state WHERE id=1;
            DELETE FROM history WHERE id>$cutoff;
            DELETE FROM month_counts;
            INSERT INTO month_counts SELECT month,count(*) FROM history GROUP BY month;
            DELETE FROM previous_state;
            UPDATE metadata SET value=CAST(CAST(value AS INTEGER)+1 AS TEXT) WHERE key='revision';
            """;
        cmd.Parameters.AddWithValue("$state",payload);cmd.Parameters.AddWithValue("$cutoff",cutoff);
        cmd.ExecuteNonQuery();tx.Commit();
        cmd.Transaction=null;cmd.Parameters.Clear();cmd.CommandText="PRAGMA quick_check";
        if((string?)cmd.ExecuteScalar()!="ok")throw new InvalidDataException("復元データの整合性を確認できません。");
    }
}
