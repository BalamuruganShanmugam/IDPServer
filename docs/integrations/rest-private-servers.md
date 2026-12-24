# REST destinations on a private network

Applies to REST destinations, their OAuth token URL, and an API address set in a schema. Work item 0001.

## The rule

The rules are the same as for SFTP ([sftp-private-servers.md](sftp-private-servers.md)):

- The server name is looked up first. If **any** of its addresses is private, the connection is refused.
- Bold IDP connects to the address it checked, not to the name, so a later DNS change cannot redirect it.
- Private means 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 100.64.0.0/10 and fc00::/7.
- Never allowed, even when listed: this computer (127.0.0.0/8, ::1, localhost), link-local addresses (169.254.0.0/16, fe80::/10),
  cloud metadata and platform addresses, multicast and reserved addresses.

The messages are the same too: "This server is on a private network. Ask an administrator to allow it." and "This server address is not
allowed."

## Allow a server

REST has its own setting. A server listed under `Sftp` is not allowed for REST. Add `name:port`, then restart the API.

```json
"Rest": {
  "AllowedPrivateServers": [ "erp.company.local:443", "192.168.10.30:8080" ]
}
```

```
Rest__AllowedPrivateServers__0=erp.company.local:443
```

- Always write the port: 443 for `https://` and 80 for `http://` when the URL has none.
- Write the name exactly as in the URL. A name does not allow its address, and an address does not allow its name.
- When the OAuth token URL is on another private server, list that one too.
- IPv6 addresses need brackets. No wildcards. The API does not start while an entry is not valid.

## What an upgrade blocks

After the upgrade, these stop working until their server is listed:

- REST destinations (and token URLs) on 100.64.0.0/10, for example some VPN and cloud-internal networks, or on private IPv6 (fc00::/7).
- An API address set in a **schema** that is on any private address. Before, this address was not checked.

These stop working and cannot be listed:

- Multicast and reserved addresses, and the Azure platform address 168.63.129.16.
- For an API address set in a schema: also `localhost`, 127.0.0.1, ::1 and link-local addresses.

10.x, 172.16–31.x and 192.168.x were already refused for REST destinations. They can now be allowed with the list.

Nothing is deleted. Exports to a refused server fail with the message and follow the normal retries. Once the server is listed, retry the
failed exports. To avoid an interruption, list the servers **before** the upgrade; an older version ignores the setting.

## Outgoing proxy

When the server reaches the internet through a proxy (`HTTPS_PROXY`, or the Windows proxy settings), the proxy looks up the name and
connects, not Bold IDP. Bold IDP still refuses names it can look up itself and finds private. For other names the proxy must enforce the
rules of your network.
