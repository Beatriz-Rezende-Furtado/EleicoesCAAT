using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Google.Apis.Auth.OAuth2;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

const string FirebaseDatabaseUrl =
    "https://eleicoescaat-default-rtdb.firebaseio.com/";

const string FirebasePath = "eleicao.json";

var apuracao = new DateTime(2026, 12, 11, 20, 45, 0);

DateTime AgoraMt() =>
    DateTime.UtcNow.AddHours(-4);

var caminhoCredencial =
    Environment.GetEnvironmentVariable("GOOGLE_APPLICATION_CREDENTIALS")
    ?? "/etc/secrets/firebase-service-account.json";

if (!File.Exists(caminhoCredencial))
{
    caminhoCredencial = "firebase-service-account.json";
}

if (!File.Exists(caminhoCredencial))
{
    throw new FileNotFoundException(
        "Credencial do Firebase não encontrada."
    );
}

var credencial = CredentialFactory
    .FromFile<ServiceAccountCredential>(caminhoCredencial)
    .ToGoogleCredential()
    .CreateScoped(
        "https://www.googleapis.com/auth/firebase.database",
        "https://www.googleapis.com/auth/userinfo.email"
    );

var http = new HttpClient();

var opcoesJson = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true
};

var urlFirebase =
    FirebaseDatabaseUrl.TrimEnd('/') + "/" + FirebasePath;

async Task<HttpRequestMessage> CriarRequisicaoAsync(
    HttpMethod metodo,
    string url
)
{
    var token = await ((ITokenAccess)credencial.UnderlyingCredential)
        .GetAccessTokenForRequestAsync();

    var request = new HttpRequestMessage(metodo, url);

    request.Headers.Authorization =
        new AuthenticationHeaderValue("Bearer", token);

    return request;
}

async Task<ElectionData> LerDadosAsync()
{
    using var request = await CriarRequisicaoAsync(
        HttpMethod.Get,
        urlFirebase
    );

    using var response = await http.SendAsync(request);

    var json = await response.Content.ReadAsStringAsync();

    response.EnsureSuccessStatusCode();

    var dados = JsonSerializer.Deserialize<ElectionData>(
        json,
        opcoesJson
    ) ?? new ElectionData();

    dados.Eleitores ??= new Dictionary<string, Eleitor>();
    dados.Chapas ??= new Dictionary<string, int>();

    return dados;
}

async Task<(ElectionData Dados, string Etag)> LerDadosComEtagAsync()
{
    using var request = await CriarRequisicaoAsync(
        HttpMethod.Get,
        urlFirebase
    );

    request.Headers.TryAddWithoutValidation(
        "X-Firebase-ETag",
        "true"
    );

    using var response = await http.SendAsync(request);

    var json = await response.Content.ReadAsStringAsync();

    response.EnsureSuccessStatusCode();

    string? etag = response.Headers.ETag?.ToString();

    if (string.IsNullOrWhiteSpace(etag) &&
        response.Headers.TryGetValues("ETag", out var valoresEtag))
    {
        etag = valoresEtag.FirstOrDefault();
    }

    if (string.IsNullOrWhiteSpace(etag))
    {
        var cabecalhos = string.Join(
            " | ",
            response.Headers.Select(h =>
                $"{h.Key}: {string.Join(", ", h.Value)}")
        );

        throw new Exception(
            $"Firebase não retornou ETag. " +
            $"Status: {(int)response.StatusCode}. " +
            $"Cabeçalhos: {cabecalhos}. " +
            $"Resposta: {json}"
        );
    }

    var dados = JsonSerializer.Deserialize<ElectionData>(
        json,
        opcoesJson
    ) ?? new ElectionData();

    dados.Eleitores ??= new Dictionary<string, Eleitor>();
    dados.Chapas ??= new Dictionary<string, int>();

    return (dados, etag);
}

async Task<ElectionData> AtualizarDadosAsync(
    Func<ElectionData, bool> alterar
)
{
    for (int tentativa = 0; tentativa < 20; tentativa++)
    {
        var (dados, etag) = await LerDadosComEtagAsync();

        dados.Eleitores ??= new Dictionary<string, Eleitor>();
        dados.Chapas ??= new Dictionary<string, int>();

        if (dados.Chapas.Count == 0)
        {
            dados.Chapas = new Dictionary<string, int>
            {
                ["ERROR 418"] = 0,
                ["Chapa Debug"] = 0
            };
        }

        if (!alterar(dados))
        {
            return dados;
        }

        var json = JsonSerializer.Serialize(dados, opcoesJson);

        using var request = await CriarRequisicaoAsync(
            HttpMethod.Put,
            urlFirebase
        );

        request.Headers.TryAddWithoutValidation(
            "If-Match",
            etag
        );

        request.Content = new StringContent(
            json,
            Encoding.UTF8,
            "application/json"
        );

        using var response = await http.SendAsync(request);

        if (response.StatusCode == HttpStatusCode.PreconditionFailed)
        {
            await Task.Delay(50);
            continue;
        }

        response.EnsureSuccessStatusCode();

        return dados;
    }

    throw new Exception(
        "Não foi possível atualizar o Firebase após várias tentativas."
    );
}

string HashMatricula(string matricula)
{
    var bytes = SHA256.HashData(
        Encoding.UTF8.GetBytes(matricula)
    );

    return Convert.ToHexString(bytes);
}

string? Validar(Pedido p)
{
    if (AgoraMt() >= apuracao)
    {
        return "A votação foi encerrada.";
    }

    if ((p.Nome ?? "").Split(
        ' ',
        StringSplitOptions.RemoveEmptyEntries
    ).Length < 2)
    {
        return "Digite seu nome completo, com sobrenome.";
    }

    if (!Regex.IsMatch(
        p.Matricula ?? "",
        "^[0-9]{17}$"
    ))
    {
        return "A matrícula deve ter exatamente 17 dígitos, só números.";
    }

    return null;
}

static IResult Erro(string mensagem) =>
    Results.BadRequest(new { mensagem });

string ObterTotais(ElectionData dados)
{
    return string.Join(
        " | ",
        dados.Chapas.OrderBy(c => c.Key)
            .Select(c => $"{c.Key}: {c.Value} votos")
    );
}

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapPost("/api/entrar", async (Pedido p) =>
{
    if (Validar(p) is string erro)
    {
        return Erro(erro);
    }

    var dados = await LerDadosAsync();

    var matriculaHash = HashMatricula(p.Matricula!.Trim());

    return dados.Eleitores.ContainsKey(matriculaHash)
        ? Erro("Essa matrícula já votou.")
        : Results.Ok();
});

app.MapPost("/api/votar", async (Pedido p) =>
{
    if (Validar(p) is string erro)
    {
        return Erro(erro);
    }

    if (string.IsNullOrWhiteSpace(p.Chapa))
    {
        return Erro("Selecione uma chapa.");
    }

    var matricula = p.Matricula!.Trim();
    var matriculaHash = HashMatricula(matricula);

    string? erroVoto = null;

    var dados = await AtualizarDadosAsync(dados =>
    {
        erroVoto = null;

        if (dados.Eleitores.ContainsKey(matriculaHash))
        {
            erroVoto = "Essa matrícula já votou.";
            return false;
        }

        if (!dados.Chapas.ContainsKey(p.Chapa))
        {
            erroVoto = "Chapa inválida.";
            return false;
        }

        dados.Eleitores[matriculaHash] = new Eleitor
        {
            Nome = p.Nome!.Trim(),
            Matricula = matricula,
            Chapa = p.Chapa!
        };

        dados.Chapas[p.Chapa]++;

        return true;
    });

    if (erroVoto != null)
    {
        return Erro(erroVoto);
    }

    app.Logger.LogInformation(
        "VOTO REGISTRADO | {Totais}",
        ObterTotais(dados)
    );

    return Results.Ok();
});

app.MapGet("/api/resultado", async () =>
{
    if (AgoraMt() < apuracao)
    {
        return Erro(
            "A apuração será em 11/12/2026, às 20h45."
        );
    }

    var dados = await LerDadosAsync();

    var lista = dados.Chapas
        .OrderByDescending(c => c.Value)
        .Select(c => new
        {
            chapa = c.Key,
            votos = c.Value
        })
        .ToList();

    return Results.Ok(lista);
});

app.Run();

record Pedido(
    string? Nome,
    string? Matricula,
    string? Chapa
);

public class ElectionData
{
    public Dictionary<string, Eleitor> Eleitores { get; set; }
        = new();

    public Dictionary<string, int> Chapas { get; set; }
        = new();
}

public class Eleitor
{
    public string Nome { get; set; } = "";
    public string Matricula { get; set; } = "";
    public string Chapa { get; set; } = "";
}