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
        1 or 12 => "Niko's Impostor Server ha cerrado.\nElimina este servidor de tu lista y considera usar otro.",
        2 => "O Niko's Impostor Server foi encerrado.\nRemova este servidor da sua lista e considere usar outro.",
        3 => "O Niko's Impostor Server foi encerrado.\nRemova este servidor da sua lista e considere utilizar outro.",
        4 => "Niko's Impostor Server가 종료되었습니다.\n목록에서 이 서버를 삭제하고 다른 서버 이용을 고려해 주세요.",
        5 => "Работа Niko's Impostor Server прекращена.\nУдалите его из списка серверов и рассмотрите возможность перейти на другой сервер.",
        6 => "Niko's Impostor Server is gesloten.\nVerwijder deze server uit je lijst en overweeg een andere server te gebruiken.",
        7 => "Sarado na ang Niko's Impostor Server.\nPakitanggal ito sa listahan ng mga server at pag-isipang gumamit ng ibang server.",
        8 => "Niko's Impostor Server a fermé.\nVeuillez le retirer de votre liste de serveurs et envisager d'en utiliser un autre.",
        9 => "Niko's Impostor Server wurde abgeschaltet.\nBitte entferne ihn aus deiner Serverliste und erwäge, einen anderen Server zu nutzen.",
        10 => "Niko's Impostor Server è stato chiuso.\nRimuovilo dall'elenco dei server e valuta se usarne un altro.",
        11 => "Niko's Impostor Server はサービスを終了しました。\nサーバー一覧から削除し、別のサーバーの利用をご検討ください。",
        13 => "Niko's Impostor Server 已关闭。\n请将其从服务器列表中移除，并考虑改用其他服务器。",
        14 => "Niko's Impostor Server 已關閉。\n請將它從伺服器清單中移除，並考慮改用其他伺服器。",
        15 => "Tá Niko's Impostor Server dúnta.\nBain de do liosta freastalaithe é, le do thoil, agus smaoinigh ar fhreastalaí eile a úsáid.",
        _ => "Niko's Impostor Server has been shut down.\nPlease remove it from your server list and consider using another server.",
    };
}
