using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SQLitePCL;

Batteries.Init();

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApiDocument(config =>
{
    config.DocumentName = "TodoAPI";
    config.Title = "TodoAPI v1";
    config.Version = "v1";
});

var app = builder.Build();

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex)
    {
        context.Response.StatusCode = 500;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "Internal server error",
            message = ex.Message
        });
    }
});

if (app.Environment.IsDevelopment())
{
    app.UseOpenApi();
    app.UseSwaggerUi(config =>
    {
        config.DocumentTitle = "TodoAPI";
        config.Path = "/swagger";
        config.DocumentPath = "/swagger/{documentName}/swagger.json";
        config.DocExpansion = "list";
    });
}

static SqliteConnection GetConnection()
{
    try
    {
        var dbPath = Path.Combine(AppContext.BaseDirectory, "dataBase.db");

        Console.WriteLine($"Database path: {dbPath}");

        var connection = new SqliteConnection($"Data Source={dbPath}");
        connection.Open();

        var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();

        return connection;
    }
    catch (Exception ex)
    {
        throw new Exception("Database connection failed: " + ex.Message);
    }
}


using (var connection = GetConnection())
{
    var command = connection.CreateCommand();

    command.CommandText =
    """
    CREATE TABLE IF NOT EXISTS Player(
        Id INTEGER PRIMARY KEY,
        Name TEXT
    );

    CREATE TABLE IF NOT EXISTS Game(
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        Version INTEGER,
        IdPlayerSet INTEGER,
        HeatMap BLOB,
        Gamemode INTEGER,
        MapName TEXT,
        Duration REAL
    );

    CREATE TABLE IF NOT EXISTS GamePlayerSet(
        Id INTEGER,
        IdGame INTEGER,
        IdPlayer INTEGER,
        FOREIGN KEY (IdGame) REFERENCES Game(Id),
        FOREIGN KEY (IdPlayer) REFERENCES Player(Id)
    );

    CREATE TABLE IF NOT EXISTS Score(
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        IdGame INTEGER,
        IdPlayer INTEGER,
        Points INTEGER,
        FOREIGN KEY (IdGame) REFERENCES Game(Id),
        FOREIGN KEY (IdPlayer) REFERENCES Player(Id)
    );

    CREATE TABLE IF NOT EXISTS Death(
        Id INTEGER PRIMARY KEY AUTOINCREMENT,
        VictimId INTEGER,
        KillerId INTEGER,
        Weapon INTEGER,
        Distance REAL,
        IdGame INTEGER,
        Time REAL,
        FOREIGN KEY (VictimId) REFERENCES Player(Id),
        FOREIGN KEY (KillerId) REFERENCES Player(Id),
        FOREIGN KEY (IdGame) REFERENCES Game(Id)
    );
    """;

    command.ExecuteNonQuery();
}

app.MapGet("/", () =>
{
    return "API Playtest + Heatmap";
});

app.MapPost("/player/add", (Player player) =>
{
    try
    {
        if (string.IsNullOrWhiteSpace(player.Name))
            return Results.BadRequest("Player name is required");

        using var connection = GetConnection();
        var command = connection.CreateCommand();

        command.CommandText =
        """
        INSERT OR IGNORE INTO Player (Id, Name)
        VALUES ($id, $name)
        """;

        command.Parameters.AddWithValue("$id", player.Id);
        command.Parameters.AddWithValue("$name", player.Name);

        command.ExecuteNonQuery();

        return Results.Ok(new { inserted = player });
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new { error = "Database error", message = ex.Message });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/game/add", (Game game) =>
{
    try
    {
        using var connection = GetConnection();
        var command = connection.CreateCommand();

        // Décoder la Base64 en bytes pour le stockage BLOB
        byte[]? heatmapBytes = null;
        if (!string.IsNullOrEmpty(game.HeatMap))
        {
            try { heatmapBytes = Convert.FromBase64String(game.HeatMap); }
            catch { return Results.BadRequest(new { error = "HeatMap Base64 invalide" }); }
        }

        command.CommandText =
        """
        INSERT INTO Game
        (Version, IdPlayerSet, HeatMap, Gamemode, MapName, Duration)
        VALUES
        ($version, $playerSet, $heatMap, $gameMode, $mapName, $duration)
        """;

        command.Parameters.AddWithValue("$version", game.Version);
        command.Parameters.AddWithValue("$playerSet", game.IdPlayerSet);
        command.Parameters.AddWithValue("$heatMap", heatmapBytes ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$gameMode", game.GameMode);
        command.Parameters.AddWithValue("$mapName", game.MapName);
        command.Parameters.AddWithValue("$duration", game.Duration);

        command.ExecuteNonQuery();
        return Results.Ok(new { inserted = game });
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new
        {
            error = "Database error",
            message = ex.Message,
            sqliteErrorCode = ex.SqliteErrorCode,
            extendedErrorCode = ex.SqliteExtendedErrorCode
        });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/gameplayerset/add", (GamePlayerSetBatch batch) =>
{
    try
    {
        using var connection = GetConnection();

        foreach (var gps in batch.GamePlayerSets)
        {
            // Vérif KillerId
            var checkKiller = connection.CreateCommand();
            checkKiller.CommandText = "SELECT COUNT(*) FROM Player WHERE Id = $id";
            checkKiller.Parameters.AddWithValue("$id", gps.IdPlayer);
            if ((long)checkKiller.ExecuteScalar() == 0)
                return Results.BadRequest(new { error = $"KillerId {gps.IdPlayer} n'existe pas dans Player" });

            // Vérif IdGame
            var checkGame = connection.CreateCommand();
            checkGame.CommandText = "SELECT COUNT(*) FROM Game WHERE Id = $id";
            checkGame.Parameters.AddWithValue("$id", gps.IdGame);
            if ((long)checkGame.ExecuteScalar() == 0)
                return Results.BadRequest(new { error = $"IdGame {gps.IdGame} n'existe pas dans Game" });

            var command = connection.CreateCommand();

            command.CommandText =
            """
            INSERT INTO GamePlayerSet
            (Id, IdGame, IdPlayer)
            VALUES
            ($id, $gameId, $playerId)
            """;

            command.Parameters.AddWithValue("$id", gps.Id);
            command.Parameters.AddWithValue("$gameId", gps.IdGame);
            command.Parameters.AddWithValue("$playerId", gps.IdPlayer);

            command.ExecuteNonQuery();
        }

        return Results.Ok(new { inserted = batch.GamePlayerSets.Count });
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new
        {
            error = "Database error",
            message = ex.Message,
            sqliteErrorCode = ex.SqliteErrorCode,
            extendedErrorCode = ex.SqliteExtendedErrorCode
        });
    }
    catch (Exception ex)
    {
        return Results.Problem(detail: ex.ToString(), title: ex.GetType().Name, statusCode: 500);
    }
});

app.MapPost("/score/add", (ScoreBatch batch) =>
{
    try
    {
        using var connection = GetConnection();

        foreach (var score in batch.Scores)
        {
            var command = connection.CreateCommand();

            command.CommandText =
            """
            INSERT INTO Score
            (IdGame, IdPlayer, Points)
            VALUES
            ($gameId, $playerId, $points)
            """;

            command.Parameters.AddWithValue("$gameId", score.IdGame);
            command.Parameters.AddWithValue("$playerId", score.IdPlayer);
            command.Parameters.AddWithValue("$points", score.Points);

            command.ExecuteNonQuery();
        }

        return Results.Ok(new { inserted = batch.Scores.Count });
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new { error = "Database error", message = ex.Message });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapPost("/death/add", (DeathBatch batch) =>
{
    try
    {
        using var connection = GetConnection();

        foreach (var death in batch.Deaths)
        {
            // Vérif VictimId
            var checkVictim = connection.CreateCommand();
            checkVictim.CommandText = "SELECT COUNT(*) FROM Player WHERE Id = $id";
            checkVictim.Parameters.AddWithValue("$id", death.VictimId);
            if ((long)checkVictim.ExecuteScalar() == 0)
                return Results.BadRequest(new { error = $"VictimId {death.VictimId} n'existe pas dans Player" });

            // Vérif KillerId
            var checkKiller = connection.CreateCommand();
            checkKiller.CommandText = "SELECT COUNT(*) FROM Player WHERE Id = $id";
            checkKiller.Parameters.AddWithValue("$id", death.KillerId);
            if ((long)checkKiller.ExecuteScalar() == 0)
                return Results.BadRequest(new { error = $"KillerId {death.KillerId} n'existe pas dans Player" });

            // Vérif IdGame
            var checkGame = connection.CreateCommand();
            checkGame.CommandText = "SELECT COUNT(*) FROM Game WHERE Id = $id";
            checkGame.Parameters.AddWithValue("$id", death.IdGame);
            if ((long)checkGame.ExecuteScalar() == 0)
                return Results.BadRequest(new { error = $"IdGame {death.IdGame} n'existe pas dans Game" });

            var command = connection.CreateCommand();
            command.CommandText =
            """
            INSERT INTO Death
            (VictimId, KillerId, Weapon, Distance, IdGame, Time)
            VALUES
            ($victimId, $killerId, $weapon, $distance, $gameId, $time)
            """;

            command.Parameters.AddWithValue("$victimId", death.VictimId);
            command.Parameters.AddWithValue("$killerId", death.KillerId);
            command.Parameters.AddWithValue("$weapon", death.Weapon);
            command.Parameters.AddWithValue("$distance", death.Distance);
            command.Parameters.AddWithValue("$gameId", death.IdGame);
            command.Parameters.AddWithValue("$time", death.Time);

            command.ExecuteNonQuery();
        }

        return Results.Ok(new { inserted = batch.Deaths.Count });
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new
        {
            error = "Database error",
            message = ex.Message,
            sqliteErrorCode = ex.SqliteErrorCode,
            extendedErrorCode = ex.SqliteExtendedErrorCode
        });
    }
    catch (Exception ex)
    {
        return Results.Problem(detail: ex.ToString(), title: ex.GetType().Name, statusCode: 500);
    }
});

app.MapGet("/player/exists/{id}", (long id) =>
{
    try
    {
        using var connection = GetConnection();
        var command = connection.CreateCommand();

        command.CommandText = "SELECT COUNT(*) FROM Player WHERE Id = $id";
        command.Parameters.AddWithValue("$id", id);

        var count = (long)command.ExecuteScalar();

        return Results.Ok(new { exists = count > 0 });
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new { error = "Database error", message = ex.Message });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapGet("/game/lastid", () =>
{
    try
    {
        using var connection = GetConnection();
        var command = connection.CreateCommand();

        command.CommandText =
        """
        SELECT COALESCE(MAX(Id), 0)
        FROM Game
        """;

        var result = (long)command.ExecuteScalar();

        return Results.Ok(new { lastGameId = result });
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new { error = "Database error", message = ex.Message });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapGet("/query", (string cmd) =>
{
    try
    {
        if (string.IsNullOrWhiteSpace(cmd))
            return Results.BadRequest("Query is empty");

        var cleanCmd = cmd.Trim().ToLower();

        if (!cleanCmd.StartsWith("select"))
            return Results.BadRequest("Only SELECT allowed");

        if (cleanCmd.Contains("drop") || cleanCmd.Contains("delete") ||
            cleanCmd.Contains("insert") || cleanCmd.Contains("update"))
            return Results.BadRequest("Forbidden keywords detected");

        using var connection = GetConnection();
        var command = connection.CreateCommand();
        command.CommandText = cmd;

        using var reader = command.ExecuteReader();

        var rows = new List<Dictionary<string, object>>();

        while (reader.Read())
        {
            var row = new Dictionary<string, object>();

            for (int i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.GetValue(i);
            }

            rows.Add(row);
        }

        return Results.Ok(rows);
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new { error = "SQL error", message = ex.Message });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapGet("/schema", () =>
{
    try
    {
        using var connection = GetConnection();
        var result = new Dictionary<string, object>();

        // Liste des tables
        var tablesCmd = connection.CreateCommand();
        tablesCmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name != 'sqlite_sequence' ORDER BY name"; ;
        using var tablesReader = tablesCmd.ExecuteReader();

        var tables = new List<string>();
        while (tablesReader.Read())
            tables.Add(tablesReader.GetString(0));

        tablesReader.Close();

        // Colonnes de chaque table
        var schema = new Dictionary<string, List<Dictionary<string, object>>>();

        foreach (var table in tables)
        {
            // Colonnes de base (6 colonnes : 0-5)
            var colsCmd = connection.CreateCommand();
            colsCmd.CommandText = $"PRAGMA table_info({table})";
            using var colsReader = colsCmd.ExecuteReader();

            var columns = new List<Dictionary<string, object>>();
            while (colsReader.Read())
            {
                columns.Add(new Dictionary<string, object>
                {
                    ["cid"] = colsReader.GetValue(0),
                    ["name"] = colsReader.GetValue(1),
                    ["type"] = colsReader.GetValue(2),
                    ["notNull"] = colsReader.GetValue(3),
                    ["defaultValue"] = colsReader.GetValue(4),
                    ["primaryKey"] = colsReader.GetValue(5),
                    ["autoIncrement"] = 0,
                    ["unique"] = 0
                });
            }
            colsReader.Close();

            // AutoIncrement : checker sqlite_master
            var aiCmd = connection.CreateCommand();
            aiCmd.CommandText = $"SELECT sql FROM sqlite_master WHERE type='table' AND name='{table}'";
            var sql = aiCmd.ExecuteScalar()?.ToString() ?? "";
            bool tableHasAutoIncrement = sql.ToUpper().Contains("AUTOINCREMENT");

            // Unique : via index_list + index_info
            var uniqueCols = new HashSet<string>();
            var idxCmd = connection.CreateCommand();
            idxCmd.CommandText = $"PRAGMA index_list({table})";
            using var idxReader = idxCmd.ExecuteReader();

            var indexes = new List<(string name, bool unique)>();
            while (idxReader.Read())
            {
                bool isUnique = idxReader.GetValue(2).ToString() == "1";
                if (isUnique)
                    indexes.Add((idxReader.GetString(1), true));
            }
            idxReader.Close();

            foreach (var (idxName, _) in indexes)
            {
                var infoCmd = connection.CreateCommand();
                infoCmd.CommandText = $"PRAGMA index_info({idxName})";
                using var infoReader = infoCmd.ExecuteReader();
                while (infoReader.Read())
                    uniqueCols.Add(infoReader.GetString(2));
            }

            // Appliquer autoIncrement et unique sur chaque colonne
            foreach (var col in columns)
            {
                bool isPK = col["primaryKey"].ToString() == "1";
                col["autoIncrement"] = (isPK && tableHasAutoIncrement) ? "1" : "0";
                col["unique"] = uniqueCols.Contains(col["name"].ToString()) ? "1" : "0";
            }

            schema[table] = columns;
        }

        // Foreign keys de chaque table
        var foreignKeys = new Dictionary<string, List<Dictionary<string, object>>>();

        foreach (var table in tables)
        {
            var fkCmd = connection.CreateCommand();
            fkCmd.CommandText = $"PRAGMA foreign_key_list({table})";
            using var fkReader = fkCmd.ExecuteReader();

            var fks = new List<Dictionary<string, object>>();
            while (fkReader.Read())
            {
                fks.Add(new Dictionary<string, object>
                {
                    ["from"] = fkReader.GetValue(3),
                    ["table"] = fkReader.GetValue(2),
                    ["to"] = fkReader.GetValue(4)
                });
            }

            if (fks.Count > 0)
                foreignKeys[table] = fks;
        }

        return Results.Ok(new { tables = schema, foreignKeys });
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new { error = "Database error", message = ex.Message });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.MapGet("/game/{id}/heatmap", (int id) =>
{
    try
    {
        using var connection = GetConnection();
        var command = connection.CreateCommand();

        command.CommandText = "SELECT HeatMap FROM Game WHERE Id = $id";
        command.Parameters.AddWithValue("$id", id);

        var result = command.ExecuteScalar();

        if (result == null || result == DBNull.Value)
            return Results.NotFound(new { error = $"Aucune heatmap pour la partie {id}" });

        // SQLite retourne les BLOB comme byte[]
        byte[] heatmapBytes = (byte[])result;
        string base64 = Convert.ToBase64String(heatmapBytes);

        return Results.Ok(new { gameId = id, heatmap = base64 });
    }
    catch (SqliteException ex)
    {
        return Results.BadRequest(new { error = "Database error", message = ex.Message });
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message);
    }
});

app.Urls.Add("http://0.0.0.0:5000");

app.Run();


// ============================
// DATA STRUCTURES
// ============================

record GamePlayerSetBatch
(
    List<GamePlayerSet> GamePlayerSets
);

record ScoreBatch
(
    List<Score> Scores
);

record DeathBatch
(
    List<Death> Deaths
);

record Player
(
    long Id,
    string Name
);

record Game
(
    //int Id,
    int Version,
    int IdPlayerSet,
    string HeatMap,
    int GameMode,
    string MapName,
    float Duration
);

record GamePlayerSet
(
    int Id,
    int IdGame,
    long IdPlayer
);

record Score
(
    //int Id,
    int IdGame,
    long IdPlayer,
    int Points
);

record Death
(
    //int Id,
    long VictimId,
    long KillerId,
    int Weapon,
    float Distance,
    int IdGame,
    float Time
);