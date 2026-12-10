using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var caminhoBanco = Environment.GetEnvironmentVariable("ELEICOES_DB_PATH");

if (string.IsNullOrWhiteSpace(caminhoBanco))
    caminhoBanco = "eleicoes.db";

var pastaBanco = Path.GetDirectoryName(Path.GetFullPath(caminhoBanco));

if (!string.IsNullOrEmpty(pastaBanco))
    Directory.CreateDirectory(pastaBanco);

var conexaoString = new SqliteConnectionStringBuilder
{
    DataSource = caminhoBanco
}.ToString();

var apuracao = new DateTime(2026, 12, 11, 20, 45, 0);

DateTime AgoraMt() =>
    DateTime.SpecifyKind(DateTime.UtcNow.AddHours(-4), DateTimeKind.Unspecified);

using (var db = Abrir())
{
    Comando(db, """
        CREATE TABLE IF NOT EXISTS Eleitores (
            Matricula TEXT PRIMARY KEY,
            Nome TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS Chapas (
            Nome TEXT PRIMARY KEY,
            Votos INTEGER NOT NULL DEFAULT 0
        );

        INSERT OR IGNORE INTO Chapas (Nome)
        VALUES ('ERROR 418'), ('ERROR 2');
        """).ExecuteNonQuery();
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/api/entrar", (Pedido p) =>
{
    if (Validar(p) is string erro)
        return Erro(erro);

    using var db = Abrir();

    var cmd = Comando(
        db,
        "SELECT COUNT(*) FROM Eleitores WHERE Matricula = $m"
    );

    cmd.Parameters.AddWithValue("$m", p.Matricula);

    return (long)cmd.ExecuteScalar()! > 0
        ? Erro("Essa matrícula já votou.")
        : Results.Ok();
});

app.MapPost("/api/votar", (Pedido p) =>
{
    if (Validar(p) is string erro)
        return Erro(erro);

    using var db = Abrir();
    using var tx = db.BeginTransaction();

    var voto = Comando(
        db,
        "UPDATE Chapas SET Votos = Votos + 1 WHERE Nome = $c",
        tx
    );

    voto.Parameters.AddWithValue("$c", p.Chapa ?? "");

    if (voto.ExecuteNonQuery() == 0)
        return Erro("Chapa inválida.");

    // Registra o eleitor sem associá-lo à chapa escolhida.
    var eleitor = Comando(
        db,
        """
        INSERT OR IGNORE INTO Eleitores (Matricula, Nome)
        VALUES ($m, $n)
        """,
        tx
    );

    eleitor.Parameters.AddWithValue("$m", p.Matricula);
    eleitor.Parameters.AddWithValue("$n", p.Nome!.Trim());

    if (eleitor.ExecuteNonQuery() == 0)
        return Erro("Essa matrícula já votou.");

    tx.Commit();

    app.Logger.LogInformation(
        "VOTO REGISTRADO | {Totais}",
        ObterTotais(db)
    );

    return Results.Ok();
});

app.MapGet("/api/resultado", () =>
{
    if (AgoraMt() < apuracao)
        return Erro("A apuração será em 11/12/2026, às 20h45.");

    using var db = Abrir();

    using var r = Comando(
        db,
        "SELECT Nome, Votos FROM Chapas ORDER BY Votos DESC"
    ).ExecuteReader();

    var lista = new List<object>();

    while (r.Read())
    {
        lista.Add(new
        {
            chapa = r.GetString(0),
            votos = r.GetInt64(1)
        });
    }

    return Results.Ok(lista);
});

app.Run();

string? Validar(Pedido p)
{
    if (AgoraMt() >= apuracao)
        return "A votação foi encerrada.";

    if ((p.Nome ?? "").Split(
        ' ',
        StringSplitOptions.RemoveEmptyEntries
    ).Length < 2)
        return "Digite seu nome completo, com sobrenome.";

    if (!Regex.IsMatch(
        p.Matricula ?? "",
        "^[0-9]{17,}$"
    ))
        return "A matrícula deve ter no mínimo 17 dígitos, só números.";

    return null;
}

string ObterTotais(SqliteConnection db)
{
    using var r = Comando(
        db,
        "SELECT Nome, Votos FROM Chapas ORDER BY Nome"
    ).ExecuteReader();

    var totais = new List<string>();

    while (r.Read())
    {
        totais.Add($"{r.GetString(0)}: {r.GetInt64(1)} votos");
    }

    return string.Join(" | ", totais);
}

static IResult Erro(string mensagem) =>
    Results.BadRequest(new { mensagem });

SqliteConnection Abrir()
{
    var db = new SqliteConnection(conexaoString);
    db.Open();
    return db;
}

static SqliteCommand Comando(
    SqliteConnection db,
    string sql,
    SqliteTransaction? tx = null
)
{
    var cmd = db.CreateCommand();
    cmd.CommandText = sql;
    cmd.Transaction = tx;
    return cmd;
}

record Pedido(string? Nome, string? Matricula, string? Chapa);
