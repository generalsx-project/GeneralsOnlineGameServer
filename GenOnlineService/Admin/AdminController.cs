/*
**    GeneralsOnline Game Services - Backend Services for Command & Conquer Generals Online: Zero Hour
**    Copyright (C) 2025  GeneralsOnline Development Team
**
**    This program is free software: you can redistribute it and/or modify
**    it under the terms of the GNU Affero General Public License as
**    published by the Free Software Foundation, either version 3 of the
**    License, or (at your option) any later version.
**
**    This program is distributed in the hope that it will be useful,
**    but WITHOUT ANY WARRANTY; without even the implied warranty of
**    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
**    GNU Affero General Public License for more details.
**
**    You should have received a copy of the GNU Affero General Public License
**    along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/

using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GenOnlineService.Admin
{
	public sealed class RevokeUserRequest
	{
		public string? reason { get; set; }
	}

	/// <summary>
	/// Internal admin API consumed by generalsx-admin (PHP / warroom.generalsx.org).
	/// Authenticated exclusively via the MonitorOrApiKey policy (X-Api-Key header matching API:webserver_key / API:keys).
	/// </summary>
	[ApiController]
	[Route("api/admin/v1")]
	[Authorize(Policy = "MonitorOrApiKey")]
	public class AdminController : ControllerBase
	{
		private readonly LobbyManager _lobbyManager;
		private readonly ILogger<AdminController> _logger;

		public AdminController(LobbyManager lobbyManager, ILogger<AdminController> logger)
		{
			_lobbyManager = lobbyManager;
			_logger = logger;
		}

		[HttpGet("overview")]
		public IActionResult GetOverview()
		{
			TimeSpan uptime = DateTime.Now.Subtract(Program.g_LastStartTime);
			var sessions = BuildSessionsList();
			int uniqueOnline = sessions.Select(s => s.user_id).Distinct().Count();

			return Ok(new
			{
				data = new
				{
					status = "ok",
					start_time = Program.g_LastStartTime.ToString("yyyy-MM-dd HH:mm:ss"),
					uptime_seconds = (long)uptime.TotalSeconds,
					uptime = $"{(int)uptime.TotalDays}d {uptime.Hours}h {uptime.Minutes}m",
					online_players = uniqueOnline,
					active_sessions = sessions.Count,
					active_lobbies = _lobbyManager.GetNumLobbies()
				}
			});
		}

		[HttpGet("sessions")]
		public IActionResult GetSessions()
		{
			return Ok(new { data = new { sessions = BuildSessionsList() } });
		}

		[HttpDelete("sessions/{userId:long}")]
		public async Task<IActionResult> KickSession(long userId)
		{
			int kicked = await WebSocketManager.KickUser(userId);
			_logger.LogInformation("[AdminAPI] Kicked user_id={UserId} (sessions closed={Count})", userId, kicked);
			return Ok(new { data = new { user_id = userId, kicked_sessions = kicked } });
		}

		[HttpGet("lobbies")]
		public IActionResult GetLobbies()
		{
			return Ok(new { data = new { lobbies = BuildLobbiesList() } });
		}

		[HttpDelete("lobbies/{lobbyId:long}")]
		public async Task<IActionResult> DeleteLobby(long lobbyId)
		{
			var lobby = _lobbyManager.GetLobby(lobbyId);
			if (lobby == null)
				return NotFound(new { error = new { code = "not_found", message = "Lobby not found." } });

			bool removed = await _lobbyManager.DeleteLobby(lobby);
			_logger.LogInformation("[AdminAPI] Deleted lobby_id={LobbyId} name={Name} removed={Removed}", lobbyId, lobby.Name, removed);
			return Ok(new { data = new { lobby_id = lobbyId, removed } });
		}

		[HttpPost("users/{userId:long}/revoke")]
		public async Task<IActionResult> RevokeAndKickUser(long userId, CancellationToken ct)
		{
			string reason = "Revoked via Warroom";
			try
			{
				using var reader = new StreamReader(Request.Body);
				string raw = await reader.ReadToEndAsync(ct);
				if (!String.IsNullOrWhiteSpace(raw))
				{
					var body = JsonSerializer.Deserialize<RevokeUserRequest>(raw);
					if (!String.IsNullOrWhiteSpace(body?.reason))
						reason = body!.reason!.Trim();
				}
			}
			catch
			{
				// Fallback to default reason
			}

			await TokenRevocationManager.RevokeAllTokensForUser(userId, reason);
			int kicked = await WebSocketManager.KickUser(userId);
			_logger.LogInformation("[AdminAPI] Revoked tokens & kicked user_id={UserId} reason={Reason} kicked={Kicked}", userId, reason, kicked);
			return Ok(new { data = new { user_id = userId, revoked = true, kicked_sessions = kicked } });
		}

		private sealed class SessionSnapshot
		{
			public long user_id { get; set; }
			public string display_name { get; set; } = String.Empty;
			public string status { get; set; } = String.Empty;
			public string client_id { get; set; } = String.Empty;
			public string session_type { get; set; } = String.Empty;
			public long duration_seconds { get; set; }
			public string country { get; set; } = String.Empty;
			public string continent { get; set; } = String.Empty;
			public bool is_admin { get; set; }
			public bool abandoned { get; set; }
		}

		private static List<SessionSnapshot> BuildSessionsList()
		{
			var list = new List<SessionSnapshot>();
			ConcurrentDictionary<EUserSessionType, ConcurrentDictionary<long, UserSession>> allData = WebSocketManager.GetUserDataCache();

			foreach (var perType in allData)
			{
				foreach (var entry in perType.Value)
				{
					var sess = entry.Value;
					var shared = WebSocketManager.GetSharedDataForUser(sess.m_UserID);
					string status = UserPresence.DetermineUserStatusFromAllSessions(sess.m_UserID, out _);

					list.Add(new SessionSnapshot
					{
						user_id = sess.m_UserID,
						display_name = shared?.m_strDisplayName ?? $"#{sess.m_UserID}",
						status = status,
						client_id = sess.m_client_id.ToString(),
						session_type = sess.GetSessionType().ToString(),
						duration_seconds = (long)sess.GetDuration().TotalSeconds,
						country = sess.m_strCountry ?? String.Empty,
						continent = sess.m_strContinent ?? String.Empty,
						is_admin = shared?.IsAdmin() ?? false,
						abandoned = sess.IsAbandoned()
					});
				}
			}

			return list.OrderBy(s => s.display_name, StringComparer.OrdinalIgnoreCase).ToList();
		}

		private List<object> BuildLobbiesList()
		{
			var lobbies = _lobbyManager.GetAllLobbies(-1, true, true, true, false, true);
			return lobbies.Select(l => (object)new
			{
				lobby_id = l.LobbyID,
				name = l.Name,
				state = l.State.ToString(),
				map_name = l.MapName,
				map_official = l.IsMapOfficial,
				network_room_id = l.NetworkRoomID,
				owner_id = l.Owner,
				current_players = l.NumCurrentPlayers,
				max_players = l.MaxPlayers,
				is_passworded = l.IsPassworded,
				is_tracking_stats = l.IsTrackingStats,
				region = l.Region,
				created_at = l.TimeCreated.ToString("O"),
				members = l.Members
					.Where(m => m != null && m.UserID >= 0)
					.Select(m => new
					{
						user_id = m.UserID,
						display_name = m.DisplayName,
						side = m.Side,
						team = m.Team,
						is_ready = m.IsReady,
						is_human = m.IsHuman()
					})
					.ToList()
			}).ToList();
		}
	}
}
