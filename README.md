# Deadpostor

Deadpostor 用于替换已下线的 Among Us 私服。客户端发来游戏连接后，Deadpostor 按游戏界面语言返回下线通知并断开连接。支持 16 个游戏语言 ID，未知语言回退到英语。

> Niko's Impostor Server has been shut down. Please remove it from your server list and consider using another server.
>
> [au.niko233.top](https://au.niko233.top)

## 运行

需要 .NET 10 SDK。修改 `config.json` 的 `PublicIp`（下发给客户端的 IPv4）和 `ListenPort`（基础端口），然后运行：

```sh
dotnet run -c Release
```

发布时可用 `dotnet publish -c Release`，在发布目录用 `dotnet Deadpostor.dll` 启动。服务读取程序旁的 `config.json`。

固定使用 FullDtls 端口组。设基础端口为 `p`，监听 `p/tcp`（HTTP）、`p/udp`（Hazel）、`p+2/udp`（DTLS nonce，恒为 `0`）和 `p+3/udp`（DTLS 游戏连接）。发出 nonce 后，仍存活的 nonce 连接会在 3 秒后断开。房间、筛选项及标签列表返回空，按房间码查找返回 `404 GameNotFound`。

`POST /api/user` 返回原版客户端可解析的占位 MMToken。响应为 Base64 编码的 JSON，包含请求中的 `Puid`、`ClientVersion`、十秒后的 UTC `ExpiresAt` 和占位 `Hash`。Token 响应设置 `Cache-Control: no-store`，其余 API 响应设置 `Cache-Control: public, max-age=86400`。Serilog 为游戏连接记录 `PlayerName`、原始 `Version` 和 `RemoteEndpoint`。

加密连接使用客户端信任的 RSA 证书。部署时将匹配的 PEM 证书和私钥分别放在程序旁的 `server.pem` 和 `server.key`。两个文件均缺省时，程序生成进程内的自签名证书，适用于回环测试。原版客户端的 DTLS 路径使用内置的信任证书，区域的 `UseDtls` 设置决定游戏连接走 `p+3` 还是普通 UDP 的 `p`。

## 许可

协议实现参考 Nmpostor，项目沿用 GPL-3.0。`lib/` 中的 Hazel 程序集来自 Nmpostor `c612330` 所带的同一版本，对应 Hazel 源码提交 `81352d06a5e242428184868bf6b5a9ebb302dc97`，采用 MIT 许可。 [Nmpostor](https://github.com/NikoCat233/Nmpostor) · [Impostor.Hazel](https://github.com/NikoCat233/Impostor.Hazel)
