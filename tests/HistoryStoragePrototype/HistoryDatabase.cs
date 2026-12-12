using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Isolated candidate only. The original JSON is never modified.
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
}
