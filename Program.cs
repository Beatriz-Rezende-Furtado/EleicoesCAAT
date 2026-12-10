using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

var app = WebApplication.CreateBuilder(args).Build();
const string Banco = "Data Source=eleicoes.db";
// Fim da votação e início da apuração (horário do computador que roda o servidor)
var apuracao = new DateTime(2026, 12, 11, 20, 45, 0);

// Cria o banco na primeira execução. A matrícula é o ID único do eleitor.
using (var db = Abrir())
{
    Comando(db, """
        CREATE TABLE IF NOT EXISTS Eleitores (Matricula TEXT PRIMARY KEY, Nome TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS Chapas (Nome TEXT PRIMARY KEY, Votos INTEGER NOT NULL DEFAULT 0);
        INSERT OR IGNORE INTO Chapas (Nome) VALUES ('ERROR 418'), ('ERROR 2');
        """).ExecuteNonQuery();
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/api/entrar", (Pedido p) =>
{
    if (Validar(p) is string erro) return Erro(erro);
    using var db = Abrir();
    var cmd = Comando(db, "SELECT COUNT(*) FROM Eleitores WHERE Matricula = $m");
    cmd.Parameters.AddWithValue("$m", p.Matricula);
    return (long)cmd.ExecuteScalar()! > 0 ? Erro("Essa matrícula já votou.") : Results.Ok();
});

app.MapPost("/api/votar", (Pedido p) =>
{
    if (Validar(p) is string erro) return Erro(erro);
    using var db = Abrir();
    using var tx = db.BeginTransaction();

    // O voto é secreto: o banco não liga a matrícula à chapa escolhida.
    var voto = Comando(db, "UPDATE Chapas SET Votos = Votos + 1 WHERE Nome = $c", tx);
    voto.Parameters.AddWithValue("$c", p.Chapa ?? "");
    if (voto.ExecuteNonQuery() == 0) return Erro("Chapa inválida.");

    var eleitor = Comando(db, "INSERT OR IGNORE INTO Eleitores (Matricula, Nome) VALUES ($m, $n)", tx);
    eleitor.Parameters.AddWithValue("$m", p.Matricula);
    eleitor.Parameters.AddWithValue("$n", p.Nome!.Trim());
    // Sem Commit, o voto somado acima é desfeito
    if (eleitor.ExecuteNonQuery() == 0) return Erro("Essa matrícula já votou.");

    tx.Commit();
    return Results.Ok();
});

app.MapGet("/api/resultado", () =>
{
    if (DateTime.Now < apuracao) return Erro("A apuração será em 11/12/2026, às 20h45.");
    using var db = Abrir();
    using var r = Comando(db, "SELECT Nome, Votos FROM Chapas ORDER BY Votos DESC").ExecuteReader();
    var lista = new List<object>();
    while (r.Read()) lista.Add(new { chapa = r.GetString(0), votos = r.GetInt64(1) });
    return Results.Ok(lista);
});

app.Run("http://localhost:5000");

string? Validar(Pedido p)
{
    if (DateTime.Now >= apuracao) return "A votação foi encerrada.";
    if ((p.Nome ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 2)
        return "Digite seu nome completo, com sobrenome.";
    if (!Regex.IsMatch(p.Matricula ?? "", "^[0-9]{17,}$"))
        return "A matrícula deve ter no mínimo 17 dígitos, só números.";
    return null;
}

static IResult Erro(string mensagem) => Results.BadRequest(new { mensagem });

static SqliteConnection Abrir()
{
    var db = new SqliteConnection(Banco);
    db.Open();
    return db;
}

static SqliteCommand Comando(SqliteConnection db, string sql, SqliteTransaction? tx = null)
{
    var cmd = db.CreateCommand();
    cmd.CommandText = sql;
    cmd.Transaction = tx;
    return cmd;
}

record Pedido(string? Nome, string? Matricula, string? Chapa);
