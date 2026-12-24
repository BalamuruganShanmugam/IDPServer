# SFTP servers on a private network

Applies to SFTP sources and SFTP destinations. Work item 0001.

## The rule

Bold IDP does not connect to an SFTP server on a private network unless an administrator lists that server in the server settings.
The rule covers every connection: test, save, sample file, delivery and polling.

- The server name is looked up first. If **any** of its addresses is private, the connection is refused.
- Bold IDP then connects to the address it checked, not to the name, so a later DNS change cannot redirect it.
- Private means 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 100.64.0.0/10 and fc00::/7.
- Never allowed, even when listed: this computer (127.0.0.0/8, ::1, localhost), link-local addresses (169.254.0.0/16, fe80::/10),
  cloud metadata addresses, multicast and reserved addresses.

| Message | Meaning |
|---|---|
| This server is on a private network. Ask an administrator to allow it. | Add the server to the list below. |
| This server address is not allowed. | One of its addresses is never allowed. It cannot be listed. Use a DNS name that returns only its network address. |

## Allow a server

Someone with access to the server settings adds an entry to `Sftp:AllowedPrivateServers`, then restarts the API.

appsettings.json:

```json
"Sftp": {
  "AllowedPrivateServers": [ "sftp.company.local:22", "192.168.10.20:2222" ]
}
```

Environment variables:

```
Sftp__AllowedPrivateServers__0=sftp.company.local:22
Sftp__AllowedPrivateServers__1=192.168.10.20:2222
```

- Write `name:port`, exactly as the source or destination uses it. Letter case does not matter. The port is required.
- A name does not allow its address, and an address does not allow its name. List the one that is used.
- IPv6 addresses need brackets: `[fd12:3456::1]:22`.
- Wildcards and address ranges are not supported. The API does not start while an entry is not valid, and the error names the setting.

## What an upgrade blocks

After the upgrade, these stop working until their server is listed:

- SFTP **sources** on a private address or a name that points to one. Before, sources had no check.
- SFTP **destinations** whose name points to a private address. Before, only a private address typed as the host was refused.

A server reached as `localhost`, 127.0.0.1 or ::1, or through a name that also returns one of them, stops working and cannot be listed.

Nothing is deleted. Stored settings, credentials and documents stay as they are.

- **Sources:** each poll fails and shows the message. After 10 failed polls the source goes to Error and stops polling. Once the server
  is listed, resume the source. Files stay on the server and are imported then.
- **Destinations:** exports fail with the message and follow the normal retries. Once the server is listed, retry the failed exports.

To avoid an interruption, list the private servers **before** the upgrade. An older version ignores the setting. To find them, open
Integrations and note the host and port of every SFTP source and destination that is inside your network.
