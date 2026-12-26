# 内置 TLS 证书说明

本目录是开发/测试用本地 PKI 材料：

- `ca.crt` / `ca.key`：`TVShow Local Root CA`（自签根证书，有效期 10 年）
- `server.crt` / `server.key`：`CN=TVShow Sender` 服务端证书，由上述 CA 签发，含 serverAuth 扩展与 `tvshow.local`、`localhost`、`127.0.0.1`、`192.168.1.100` SAN
- `server.ext` / `server.csr`：签发扩展与请求
- `sender/TvShow.Sender/Assets/tvshow-server.pfx`：服务端证书 + 私钥 + CA 链，密码 `tvshow-local`，作为资源嵌入 `TVShow.exe`
- `receiver/res/raw/tvshow_ca.pem`：接收端固定的根证书（从 `ca.crt` 复制）

接收端只信任这个 CA，所以控制、媒体、HTTPS 的 TLS 握手可抵御同网段中间人替换证书。客户端没有开启主机名校验，因为 PC 的局域网 IP 可能变化；安全性依赖根证书固定。

**重要**：这些密钥和证书是公开的示例/开发凭据，所有接收端共用；这不是每台电视/每台电脑的个性化身份，也不能抵御能提取 APK/EXE 的攻击者。若要用于更严格的环境，请重新生成每台发射端独有的证书，并通过带外方式（例如显示二维码）把证书/指纹导入接收端。

重新生成：

```powershell
openssl req -x509 -newkey rsa:3072 -nodes -keyout ca.key -out ca.crt -days 3650 `
  -subj '/CN=TVShow Local Root CA/O=TVShow Local' `
  -addext 'basicConstraints=critical,CA:TRUE' -addext 'keyUsage=critical,keyCertSign,cRLSign'
openssl req -newkey rsa:2048 -nodes -keyout server.key -out server.csr `
  -subj '/CN=TVShow Sender/O=TVShow Local'
openssl x509 -req -in server.csr -CA ca.crt -CAkey ca.key -CAcreateserial `
  -out server.crt -days 3650 -sha256 -extfile server.ext
openssl pkcs12 -export -out ../sender/TvShow.Sender/Assets/tvshow-server.pfx `
  -inkey server.key -in server.crt -certfile ca.crt -passout pass:tvshow-local
Copy-Item ca.crt ../receiver/res/raw/tvshow_ca.pem -Force
```

UDP 发现的预共享 AES-256 密钥同时嵌在 `DiscoveryCrypto.cs` 与 `DiscoveryClient.java` 中；更换时两端必须一起修改并重新构建。
