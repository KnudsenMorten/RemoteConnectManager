using Rcm.Core;
using Xunit;

public class FavoritesTests
{
    private static Server Server(string id, string name) => new() { Id = id, CustomerId = "c", Name = name, Address = name + ".contoso.example" };

    [Fact]
    public void They_are_remembered_by_id_only_and_a_deleted_server_disappears()
    {
        var folder = Directory.CreateTempSubdirectory("rcm-favorites").FullName;
        try
        {
            var path = Path.Combine(folder, "favorites.json");
            var (web, app, sql) = (Server("1", "WEB1"), Server("2", "APP1"), Server("3", "SQL1"));
            var favorites = new Favorites(path);
            foreach (var server in new[] { web, app, sql, sql }) favorites.Toggle(server);
            Assert.DoesNotContain("WEB1", File.ReadAllText(path));
            favorites = new Favorites(path);
            Assert.False(favorites.Contains(sql));
            Assert.Equal(["APP1", "WEB1"], favorites.In(new VaultSnapshot([], [], [web, app, sql], [])).Select(s => s.Name));
            Assert.Equal(["APP1"], favorites.In(new VaultSnapshot([], [], [app], [])).Select(s => s.Name));
            File.WriteAllText(path, "damaged");
            Assert.Empty(new Favorites(path).In(new VaultSnapshot([], [], [web], [])));
        }
        finally { Directory.Delete(folder, true); }
    }
}
