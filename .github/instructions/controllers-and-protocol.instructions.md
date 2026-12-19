---
description: "Use when adding or modifying REST controllers, WebSocket handlers, auth policies, lobby lifecycle, matchmaking, or TURN/GeoIP logic in generalsx-server."
applyTo: "GenOnlineService/Controllers/**,GenOnlineService/Constants.cs,GenOnlineService/LobbyManager.cs,GenOnlineService/MatchmakingManager.cs"
---

# Controllers, WebSocket & Protocol Instructions

- **Route convention**: Use `[Route("env/{environment}/contract/{contract_version}/[controller]")]`. Preserve existing exceptions:
  - `API_MatchHistoryController` (`Controllers/MatchUpdate/MatchUpdateController.cs`) → `.../MatchHistory`
  - `VersionCheckLegacyController` → `/cloud/env:prod/VersionCheck`
  - `WebSocketController` → `/ws`
- **Raw JSON & response casing**: Request bodies are buffered globally (`context.Request.EnableBuffering()`) and typically read manually via `StreamReader(HttpContext.Request.Body)` rather than MVC model binding. JSON serialization uses `PropertyNamingPolicy = null`, so preserve exact C# property casing expected by game clients. Wrap responses in `APIResult`.
- **Auth & token boundaries**:
  - Keep short-lived **Session** JWTs and single-use rotating **Refresh** JWTs strictly separated. Refresh tokens are accepted only on controllers/actions marked with `[RefreshTokenEndpoint]` (`LoginWithToken`, `RefreshToken`).
  - Extract JWT claims through `TokenHelper` (`Program.cs`).
  - Validate `X-Api-Key` headers through `APIKeyHelpers.ValidateKey` (`PartnerKey` vs `WebServerKey`) and use `MonitorOrApiKey` / `AnyClientOrMonitorOrApiKey` authorization policies where applicable.
- **Client IP & optional GeoIP**: Always obtain client IPs through `IPHelpers.GetClientIP(HttpContext)` (`CF-Connecting-IP` → `X-Real-IP` → `X-Forwarded-For` → `RemoteIpAddress`). Keep `GeoIpReader` optional/nullable so startup never throws when `data/GeoLite2-City.mmdb` is absent.
- **Concurrency & timer safety**:
  - Shared session, lobby, and queue state lives in `ConcurrentDictionary` / `ConcurrentList` — avoid unsynchronized mutations.
  - Never block the 5ms `LobbyManager.Tick()` loop with destructive teardown; queue destroyed lobbies for `ProcessLobbiesNeedingDestroyed()` (separate 5ms timer).
  - Outbound WebSocket frames go through `UserSession.QueueWebsocketSend` (bounded `Channel<byte[]>` drained by a single dedicated `RunSendLoop` writer per socket); never call `WebSocket.SendAsync` directly from multiple paths, and keep protocol ping/pong (`c_KeepAliveInterval` / `c_KeepAliveTimeout`) alongside legacy JSON keep-alive.
  - Serialize lobby mutations (`Members`, `Owner`, slot state, ready state, mesh-check state) through `lobby.RunExclusiveAsync(...)` (`m_LobbyGate`); never re-enter `RunExclusiveAsync` on the same lobby (enforced in Debug builds), and run kick removals after releasing the gate.
- **TURN & lobby invariants**:
  - Always clean up Cloudflare Calls TURN credentials via `TURNCredentialManager.DeleteCredentialsForUser(userID)` on leave, kick, and disconnect.
  - Preserve clean player display names in staging rooms and match history; apply optional platform tags (`[WIN]`, `[MAC]`, `[LNX]`) and continent tags only where gated by `Lobby:*` configuration.
- **Outbound HTTP**: Never instantiate `new HttpClient()` per request; reuse a shared `HttpClient` with `SocketsHttpHandler` (`PooledConnectionLifetime`) to avoid socket exhaustion (see `ExternalLeaderboardsClient.cs`).
