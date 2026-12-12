using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;

var root=Path.Combine(Path.GetTempPath(),"welfare-sqlite-prototype-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    foreach(int count in new[]{100_000,500_000,1_000_000})
    {
        string original=Path.Combine(root,"original.json"), target=Path.Combine(root,"candidate.db"), backup=Path.Combine(root,"backup.db");
        using(var file=File.Create(original))
        using(var writer=new Utf8JsonWriter(file))
        {
            writer.WriteStartObject();writer.WriteNumber("Schema",1);
            writer.WritePropertyName("Settings");writer.WriteStartObject();writer.WriteString("worker","架空担当者");writer.WriteEndObject();
            writer.WritePropertyName("Months");writer.WriteStartObject();writer.WritePropertyName("2032-03");writer.WriteStartObject();writer.WriteString("notice","124700");writer.WriteEndObject();writer.WriteEndObject();
            writer.WritePropertyName("RateSnapshots");writer.WriteStartObject();writer.WriteEndObject();writer.WriteString("RateDefaultsMonth","");
            writer.WritePropertyName("History");writer.WriteStartArray();
            for(int i=1;i<=count;i++)
            {
                writer.WriteStartObject();writer.WriteString("Timestamp","2032-03-01 12:00:00");writer.WriteString("Month",i%10==0?"2032-04":"2032-03");
                writer.WriteString("Description",i%2==0?"同じ計算結果":"架空の変更履歴 "+i);
                writer.WriteEndObject();
                if(i%10000==0)writer.Flush();
            }
            writer.WriteEndArray();writer.WriteEndObject();
        }
        var hash=HistoryDatabase.Hash(original);
        var watch=Stopwatch.StartNew();HistoryDatabase.Migrate(original,target);long migrationMs=watch.ElapsedMilliseconds;
        Need(HistoryDatabase.Hash(original)==hash,"Original changed");
        double firstPageMs,nextPageMs,saveMs,openMs;
        string state;
        watch.Restart();
        using(var db=HistoryDatabase.Open(target))
        {
            openMs=watch.Elapsed.TotalMilliseconds;
            state=Scalar(db,"SELECT payload FROM current_state WHERE id=1");
            using(var source=JsonDocument.Parse(File.ReadAllBytes(original)))
            using(var current=JsonDocument.Parse(state)){
                foreach(var property in source.RootElement.EnumerateObject())
                    if(property.Name!="History")Need(JsonElement.DeepEquals(property.Value,current.RootElement.GetProperty(property.Name)),"State mismatch");
            }
            Need(Scalar(db,"SELECT value FROM metadata WHERE key='source_sha256'")==hash,"Source digest mismatch");
            Need(Scalar(db,"SELECT n FROM month_counts WHERE month='2032-03'")== (count-count/10).ToString(),"Month count mismatch");
            Need(Scalar(db,"SELECT n FROM month_counts WHERE month='2032-04'")== (count/10).ToString(),"Other month count mismatch");
            watch.Restart();var first=HistoryDatabase.ReadPage(db,"2032-03");firstPageMs=watch.Elapsed.TotalMilliseconds;
            Need(first.Count==50&&first[0].Id==count-1,"Incorrect first page");
            watch.Restart();var next=HistoryDatabase.ReadPage(db,"2032-03",first[^1].Id);nextPageMs=watch.Elapsed.TotalMilliseconds;
            Need(next.Count==50&&next[0].Id<first[^1].Id&&first.Select(x=>x.Id).Intersect(next.Select(x=>x.Id)).Count()==0,"Incorrect next page");
            Need(HistoryDatabase.ReadPage(db,"2032-05").Count==0,"Unexpected month rows");
            using(var explain=db.CreateCommand()){
                explain.CommandText="EXPLAIN QUERY PLAN SELECT id,payload FROM history WHERE month='2032-03' AND id<100000 ORDER BY id DESC LIMIT 50";
                using var reader=explain.ExecuteReader();bool indexed=false;
                while(reader.Read())indexed|=reader.GetString(3).Contains("history_month_id");
                Need(indexed,"Missing indexed query");
            }
            string updated=state.Replace("124700","124701");
            const string record="{\"Timestamp\":\"2032-03-02\",\"Month\":\"2032-03\",\"Description\":\"検算変更\"}";
            HistoryDatabase.Save(db,updated,"2032-03",record,false);
            Need(Scalar(db,"SELECT payload FROM current_state WHERE id=1")==state,"Rollback changed state");
            Need(Scalar(db,"SELECT count(*) FROM history")==count.ToString(),"Rollback added history");
            watch.Restart();HistoryDatabase.Save(db,updated,"2032-03",record);saveMs=watch.Elapsed.TotalMilliseconds;
            Need(Scalar(db,"SELECT count(*) FROM history")== (count+1).ToString(),"Save failed to add exactly one record");
            Need(Scalar(db,"SELECT payload FROM current_state WHERE id=1")==updated,"Save failed to update state");
            using(var copy=HistoryDatabase.Open(backup,true))db.BackupDatabase(copy);
        }
        using(var restored=HistoryDatabase.Open(backup))
        {
            Need(Scalar(restored,"PRAGMA quick_check")=="ok","Backup integrity failure");
            Need(Scalar(restored,"SELECT count(*) FROM history")== (count+1).ToString(),"Backup record count mismatch");
            Need(Scalar(restored,"SELECT payload FROM current_state WHERE id=1").Contains("124701"),"Backup state mismatch");
        }
        using(var reopened=HistoryDatabase.Open(target))
            Need(HistoryDatabase.ReadPage(reopened,"2032-03")[0].Id==count+1,"Reopen lost latest record");
        Need(HistoryDatabase.Hash(original)==hash,"Original changed after save");
        Console.WriteLine(JsonSerializer.Serialize(new{count,migrationMs,openMs,firstPageMs,nextPageMs,saveMs,databaseBytes=new FileInfo(target).Length,originalUnchanged=true,result="PASS"}));
        File.Delete(original);File.Delete(target);File.Delete(backup);
    }
    string bad=Path.Combine(root,"bad.json"), failed=Path.Combine(root,"failed.db");
    File.WriteAllText(bad,"{\"Schema\":1,\"History\":[{\"Month\":\"2032-03\",\"Timestamp\":\"x\"}]}");
    var badHash=HistoryDatabase.Hash(bad);
    bool rejected=false;
    try{HistoryDatabase.Migrate(bad,failed);}catch(KeyNotFoundException){rejected=true;}
    Need(rejected&&!File.Exists(failed)&&HistoryDatabase.Hash(bad)==badHash,"Invalid migration did not fail safely");
    Console.WriteLine("PASS: lossless candidate migration, indexed pagination, commit/rollback, backup and invalid-input protection");
}
finally{Directory.Delete(root,true);}
static void Need(bool condition,string message){if(!condition)throw new InvalidDataException(message);}
static string Scalar(SqliteConnection db,string sql){using var command=db.CreateCommand();command.CommandText=sql;return Convert.ToString(command.ExecuteScalar(),System.Globalization.CultureInfo.InvariantCulture)??"";}
