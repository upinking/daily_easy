using System.Text.Json;
using Xunit;

namespace DailyEasy.Tests;

public class CommandTests
{
    [Fact]
    public void ExplicitGamesOnly()
    {
        Assert.Equal([Game.Endfield, Game.Zenless], Commands.SelectGames(["终末地", "zzz"]));
        Assert.Equal(Enum.GetValues<Game>(), Commands.SelectGames(["all"]));
        Assert.True(Commands.Valid(["run", "genshin", "endfield"]));
        Assert.False(Commands.Valid(["run"]));
        Assert.False(Commands.Valid(["run", "all", "genshin"]));
        Assert.False(Commands.Valid(["run", "原神", "genshin"]));
        Assert.False(Commands.Valid(["run", "1"]));
        Assert.False(Commands.Valid(["run", "file.exe"]));
        Assert.False(Commands.Valid(["stop", "abc"]));
        Assert.False(Commands.Valid(["history", "101"]));
        Assert.False(Commands.Valid(["history", "0"]));
    }

    [Fact]
    public void ResultLookupNeverReturnsAnotherBatch()
    {
        var folder = System.IO.Directory.CreateTempSubdirectory();
        try
        {
            var store = new LocalStore(folder.FullName);
            var now = DateTimeOffset.Now;
            var id = Guid.NewGuid();
            store.SaveHistory([new Batch(now, [], true),
                new Batch(now, [new(Game.Endfield, "快速日常", now, now, new(Outcome.Failed, "截图失败"))]) { RunId = id }]);
            Assert.Equal(4, Commands.Read(["result", Guid.NewGuid().ToString()], store).Code);
            var reply = Commands.Read(["result", id.ToString()], store);
            using var json = JsonDocument.Parse(reply.ToJson());
            var data = json.RootElement.GetProperty("data");
            Assert.Equal(id, data.GetProperty("runId").GetGuid());
            Assert.False(data.GetProperty("succeeded").GetBoolean());
            Assert.Equal("failed", data.GetProperty("items")[0].GetProperty("outcome").GetString());
            Assert.Equal(1, JsonDocument.Parse(Commands.Read(["history"], store).ToJson()).RootElement.GetProperty("data").GetArrayLength());
        }
        finally { folder.Delete(true); }
    }
}
