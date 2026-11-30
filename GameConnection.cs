using Impostor.Hazel;
using Impostor.Hazel.Abstractions;
using Serilog;

namespace Deadpostor;

internal static class GameConnection
{
    private const string WebsiteLink = """<link="https://au.niko233.top">au.niko233.top</link>""";
    private static readonly string[] LanguageNames =
    [
        "English", "Latam", "Brazilian", "Portuguese",
        "Korean", "Russian", "Dutch", "Filipino",
        "French", "German", "Italian", "Japanese",
        "Spanish", "SChinese", "TChinese", "Irish",
    ];

    public static async ValueTask SendZeroNonceAsync(NewConnectionEventArgs request)
    {
        // The stock client disconnects after reading the nonce, and Hazel releases the peer.
        using var response = MessageWriter.Get(MessageType.Reliable);
        response.StartMessage(1);
        response.Write(0u);
        response.EndMessage();
        await request.Connection.SendAsync(response);
        _ = CloseNonceConnectionAsync(request.Connection);
    }

    private static async Task CloseNonceConnectionAsync(Connection connection)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (connection.State == ConnectionState.Connected)
        {
            await connection.Disconnect("Nonce exchange timed out");
        }
    }

    public static ValueTask OnHelloAsync(NewConnectionEventArgs request, IReadOnlyDictionary<string, string>? kickMessages, bool fullDtls)
    {
        var hello = request.HandshakeData;
        int? version = null;
        string? playerName = null;
        uint language = 0;
        try
        {
            version = hello.ReadInt32();
            playerName = hello.ReadString();
            if (fullDtls)
            {
                hello.ReadBytesAndSize(); // MMToken precedes the language in a FullDtls Hello.
            }
            else
            {
                hello.ReadUInt32(); // Nonce precedes the language in a plain UDP Hello.
            }

            language = hello.ReadUInt32();
        }
        catch (InvalidDataException)
        {
            // Short or unrecognized Hellos receive the default English notice.
        }

        Log.Information("Game connection PlayerName={PlayerName} Version={Version} RemoteEndpoint={RemoteEndpoint}",
            playerName, version, request.Connection.EndPoint.ToString());

        if (language >= LanguageNames.Length)
        {
            language = 0;
        }

        var notice = kickMessages?.GetValueOrDefault(LanguageNames[language]);
        if (string.IsNullOrWhiteSpace(notice))
        {
            notice = GetDefaultNotice(language);
        }

        // Hazel ACKs the Hello after this callback. A game request confirms that the client is connected.
        var firstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        request.Connection.DataReceived = _ =>
        {
            firstRequest.TrySetResult();
            return ValueTask.CompletedTask;
        };
        _ = SendNoticeAsync(request.Connection, firstRequest.Task, notice);
        return ValueTask.CompletedTask;
    }

    private static async Task SendNoticeAsync(Connection connection, Task firstRequest, string notice)
    {
        await Task.WhenAny(firstRequest, Task.Delay(TimeSpan.FromSeconds(5)));
        if (connection.State != ConnectionState.Connected)
        {
            return;
        }

        using var response = MessageWriter.Get();
        response.Write(true); // Disconnect includes a reason message.
        response.StartMessage(0);
        response.Write((byte)8); // DisconnectReason.Custom
        response.Write(notice + "\n" + WebsiteLink);
        response.EndMessage();
        await connection.Disconnect("Deadpostor", response);
    }

    // SupportedLangs ordinals from the Among Us game Hello.
    private static string GetDefaultNotice(uint language) => language switch
    {
        1 or 12 => "¡Tu configuración para Niko regions está desactualizada!\nVuelve a instalar la configuración del servidor privado correspondiente desde el sitio oficial.",
        2 => "Sua configuração para Niko regions está desatualizada!\nReinstale a configuração do servidor privado correspondente pelo site oficial.",
        3 => "A tua configuração para Niko regions está desatualizada!\nReinstala a configuração do servidor privado correspondente a partir do site oficial.",
        4 => "오래된 설정으로 Niko regions에 접속하고 있습니다!\n공식 웹사이트에서 해당 사설 서버 설정을 다시 설치해 주세요.",
        5 => "Вы подключаетесь к Niko regions с устаревшей конфигурацией!\nПереустановите конфигурацию нужного частного сервера с официального сайта.",
        6 => "Je configuratie voor Niko regions is verouderd!\nInstalleer de configuratie voor de juiste privéserver opnieuw via de officiële website.",
        7 => "Luma na ang configuration mo para sa Niko regions!\nI-install muli ang configuration ng tamang private server mula sa opisyal na website.",
        8 => "Votre configuration pour Niko regions est obsolète !\nRéinstallez la configuration du serveur privé correspondant depuis le site officiel.",
        9 => "Deine Konfiguration für Niko regions ist veraltet!\nInstalliere die Konfiguration des passenden Privatservers von der offiziellen Website neu.",
        10 => "La tua configurazione per Niko regions è obsoleta!\nReinstalla la configurazione del server privato corrispondente dal sito ufficiale.",
        11 => "古い設定で Niko regions に接続しています！\n公式サイトから対応するプライベートサーバーの設定を入れ直してください。",
        13 => "你正在使用过时的配置连接 Niko regions！\n请到官网重新安装对应私服。",
        14 => "你正在使用過時的設定連線到 Niko regions！\n請前往官網重新安裝對應的私服。",
        15 => "Tá an chumraíocht atá á húsáid agat le Niko regions as dáta!\nAthshuiteáil cumraíocht an fhreastalaí phríobháidigh chuí ón suíomh gréasáin oifigiúil.",
        _ => "Your configuration for Niko regions is outdated!\nPlease reinstall the correct private server configuration from the official website.",
    };
}
