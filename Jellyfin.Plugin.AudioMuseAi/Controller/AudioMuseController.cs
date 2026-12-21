using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.AudioMuseAi.Configuration;
using Jellyfin.Plugin.AudioMuseAi.Models;
using Jellyfin.Plugin.AudioMuseAi.Services;
using System.Net.Http;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace Jellyfin.Plugin.AudioMuseAi.Controller
{
    /// <summary>
    /// The AudioMuse AI API controller.
    /// The backend sees every proxied call as an admin (the configured API token), so access
    /// has to be enforced here: any Jellyfin user by default, administrators where marked.
    /// </summary>
    [ApiController]
    [Authorize]
    [Route("AudioMuseAI")]
    public class AudioMuseController : ControllerBase
    {
        // Chat fields that choose where the backend sends its LLM request and API key.
        // The backend allows them for admins only, and it cannot tell who is calling.
        private static readonly string[] _adminOnlyChatFields = { "ai_provider", "ai_model", "ollama_server_url", "openai_server_url" };

        private readonly IAudioMuseService _svc;
        private readonly IHttpClientFactory _httpClientFactory;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudioMuseController"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory.</param>
        public AudioMuseController(IHttpClientFactory httpClientFactory)
        {
            _httpClientFactory = httpClientFactory;
            _svc = new AudioMuseService(httpClientFactory);
        }

        /// <summary>
        /// Provides information about the plugin version and available endpoints.
        /// </summary>
        /// <returns>An <see cref="IActionResult"/> with plugin info.</returns>
        [HttpGet("info")]
        public IActionResult GetInfo()
        {
            var version = Plugin.Instance.Version.ToString();

            var controllerType = typeof(AudioMuseController);
            var baseRoute = controllerType.GetCustomAttribute<RouteAttribute>()?.Template ?? string.Empty;

            var availableEndpoints = controllerType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .SelectMany(method => method.GetCustomAttributes<HttpMethodAttribute>()
                    .Select(attr => new
                    {
                        HttpMethod = attr.HttpMethods.FirstOrDefault(),
                        RouteTemplate = attr.Template
                    }))
                .Where(attr => attr.HttpMethod != null && attr.RouteTemplate != "info") // Exclude the info endpoint itself
                .Select(attr =>
                {
                    // Combine base route and method-specific route
                    var fullPath = $"/{baseRoute}/{attr.RouteTemplate}".Replace("//", "/");
                    return $"{attr.HttpMethod} {fullPath}";
                })
                .Distinct()
                .OrderBy(e => e)
                .ToList();

            var infoPayload = new
            {
                Version = version,
                AvailableEndpoints = availableEndpoints
            };

            return new OkObjectResult(infoPayload);
        }

        /// <summary>
        /// Health check endpoint.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>An <see cref="IActionResult"/> indicating the health status.</returns>
        [HttpGet("health")]
        public async Task<IActionResult> Health(CancellationToken cancellationToken)
        {
            var resp = await _svc.HealthCheckAsync(cancellationToken).ConfigureAwait(false);
            return resp.IsSuccessStatusCode
                ? Ok()
                : StatusCode((int)resp.StatusCode);
        }

        /// <summary>
        /// Tests connection to a specific backend URL.
        /// </summary>
        /// <param name="backendUrl">The backend URL to test.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>An <see cref="IActionResult"/> with the test result.</returns>
        [HttpPost("test_connection")]
        [Authorize(Policy = Policies.RequiresElevation)]
        public async Task<IActionResult> TestConnection([FromBody] string backendUrl, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(backendUrl))
            {
                return BadRequest(new { success = false, message = "Backend URL is required." });
            }

            try
            {
                // Use the host-provided/factory-created HttpClient with proper TLS/proxy configuration
                var client = _httpClientFactory.CreateClient();
                var trimmed = backendUrl.TrimEnd('/');
                client.BaseAddress = new System.Uri(trimmed);

                var apiToken = Plugin.Instance?.Configuration?.ApiToken;
                if (!string.IsNullOrWhiteSpace(apiToken))
                {
                    client.DefaultRequestHeaders.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiToken);
                }

                var resp = await client.GetAsync("/api/active_tasks", cancellationToken).ConfigureAwait(false);

                if (resp.IsSuccessStatusCode)
                {
                    return Ok(new { success = true, message = "✓ Connection successful!" });
                }
                else
                {
                    return StatusCode(502, new { success = false, message = $"✗ Backend returned: {resp.StatusCode}" });
                }
            }
            catch (System.ArgumentException ex)
            {
                return BadRequest(new { success = false, message = $"Invalid URL: {ex.Message}" });
            }
            catch (System.Net.Http.HttpRequestException ex)
            {
                return StatusCode(503, new { success = false, message = $"Connection failed: {ex.Message}" });
            }
            catch (System.Exception ex)
            {
                return StatusCode(500, new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        /// <summary>
        /// Retrieves playlists from the backend.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the playlists JSON.</returns>
        [HttpGet("playlists")]
        public async Task<IActionResult> GetPlaylists(CancellationToken cancellationToken)
        {
            var resp = await _svc.GetPlaylistsAsync(cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Starts an analysis job.
        /// </summary>
        /// <param name="payload">The request payload.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the response from the backend.</returns>
        [HttpPost("analysis")]
        [Authorize(Policy = Policies.RequiresElevation)]
        public async Task<IActionResult> StartAnalysis([FromBody] object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            var resp = await _svc.StartAnalysisAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Starts a clustering job.
        /// </summary>
        /// <param name="payload">The request payload.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the response from the backend.</returns>
        [HttpPost("clustering")]
        [Authorize(Policy = Policies.RequiresElevation)]
        public async Task<IActionResult> StartClustering([FromBody] object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            var resp = await _svc.StartClusteringAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Searches for tracks using CLAP query.
        /// </summary>
        /// <param name="payload">The request payload.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the response from the backend.</returns>
        [HttpPost("clap/search")]
        public async Task<IActionResult> ClapSearch([FromBody] object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            var resp = await _svc.ClapSearchAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Searches for tracks by title or artist (at least one required).
        /// </summary>
        /// <param name="title">The track title.</param>
        /// <param name="artist">The track artist.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the search results.</returns>
        [HttpGet("search_tracks")]
        public async Task<IActionResult> SearchTracks(
            [FromQuery] string? title,
            [FromQuery] string? artist,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist))
            {
                return BadRequest("Either 'title' or 'artist' query parameter must be provided.");
            }

            var resp = await _svc.SearchTracksAsync(title, artist, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Retrieves similar tracks.
        /// </summary>
        /// <param name="item_id">The item id.</param>
        /// <param name="title">The track title.</param>
        /// <param name="artist">The track artist.</param>
        /// <param name="n">The number of results to return.</param>
        /// <param name="eliminate_duplicates">Optional flag to limit songs per artist.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the similar tracks.</returns>
        [HttpGet("similar_tracks")]
        public async Task<IActionResult> GetSimilarTracks(
            [FromQuery] string? item_id,
            [FromQuery] string? title,
            [FromQuery] string? artist,
            [FromQuery] int n,
            [FromQuery] string? eliminate_duplicates,
            CancellationToken cancellationToken)
        {
            var resp = await _svc.GetSimilarTracksAsync(item_id, title, artist, n, eliminate_duplicates, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Retrieves similar artists.
        /// </summary>
        /// <param name="artist">The artist name.</param>
        /// <param name="artist_id">The artist ID.</param>
        /// <param name="n">The number of results to return.</param>
        /// <param name="ef_search">Optional HNSW search parameter.</param>
        /// <param name="include_component_matches">Optional flag to include component-level matches.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the similar artists.</returns>
        [HttpGet("similar_artists")]
        public async Task<IActionResult> GetSimilarArtists(
            [FromQuery] string? artist,
            [FromQuery] string? artist_id,
            [FromQuery] int n,
            [FromQuery] int? ef_search,
            [FromQuery] bool? include_component_matches,
            CancellationToken cancellationToken)
        {
            var resp = await _svc.GetSimilarArtistsAsync(artist, artist_id, n, ef_search, include_component_matches, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Gets the maximum distance information for a given item.
        /// Forwards the backend response 1:1.
        /// </summary>
        /// <param name="item_id">The item id.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the backend response.</returns>
        [HttpGet("max_distance")]
        public async Task<IActionResult> GetMaxDistance(
            [FromQuery] string? item_id,
            CancellationToken cancellationToken)
        {
            var resp = await _svc.GetMaxDistanceAsync(item_id, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Finds a path of similar songs between a start and end track.
        /// </summary>
        /// <param name="start_song_id">The starting song ID.</param>
        /// <param name="end_song_id">The ending song ID.</param>
        /// <param name="max_steps">Optional maximum number of steps in the path.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the path.</returns>
        [HttpGet("find_path")]
        public async Task<IActionResult> FindPath(
            [FromQuery] string start_song_id,
            [FromQuery] string end_song_id,
            [FromQuery] int? max_steps,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(start_song_id) || string.IsNullOrWhiteSpace(end_song_id))
            {
                return BadRequest("start_song_id and end_song_id are required.");
            }

            var resp = await _svc.FindPathAsync(start_song_id, end_song_id, max_steps, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Creates a new playlist.
        /// </summary>
        /// <param name="model">The playlist creation model.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the response from the backend.</returns>
        [HttpPost("create_playlist")]
        public async Task<IActionResult> CreatePlaylist([FromBody] CreatePlaylistModel model, CancellationToken cancellationToken)
        {
            var resp = await _svc.CreatePlaylistAsync(model.playlist_name, model.track_ids, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Gets the status of a specific task.
        /// </summary>
        /// <param name="task_id">The task ID.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the task status.</returns>
        [HttpGet("status/{task_id}")]
        public async Task<IActionResult> GetTaskStatus(string task_id, CancellationToken cancellationToken)
        {
            var resp = await _svc.GetTaskStatusAsync(task_id, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Cancels a specific task.
        /// </summary>
        /// <param name="task_id">The task ID.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the response from the backend.</returns>
        [HttpPost("cancel/{task_id}")]
        [Authorize(Policy = Policies.RequiresElevation)]
        public async Task<IActionResult> CancelTask(string task_id, CancellationToken cancellationToken)
        {
            var resp = await _svc.CancelTaskAsync(task_id, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Cancels all tasks of a specific type.
        /// </summary>
        /// <param name="task_type_prefix">The task type prefix.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the response from the backend.</returns>
        [HttpPost("cancel_all/{task_type_prefix}")]
        [Authorize(Policy = Policies.RequiresElevation)]
        public async Task<IActionResult> CancelAllTasksByType(string task_type_prefix, CancellationToken cancellationToken)
        {
            var resp = await _svc.CancelAllTasksByTypeAsync(task_type_prefix, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Gets the status of the most recent overall main task.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the task status.</returns>
        [HttpGet("last_task")]
        public async Task<IActionResult> GetLastTask(CancellationToken cancellationToken)
        {
            var resp = await _svc.GetLastTaskAsync(cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Gets the status of the currently active main task.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the task status.</returns>
        [HttpGet("active_tasks")]
        public async Task<IActionResult> GetActiveTasks(CancellationToken cancellationToken)
        {
            var resp = await _svc.GetActiveTasksAsync(cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /*
        /// <summary>
        /// Gets the current server configuration.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the configuration.</returns>
        [HttpGet("config")]
        public async Task<IActionResult> GetConfig(CancellationToken cancellationToken)
        {
            var resp = await _svc.GetConfigAsync(cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }
        */

        /*
        /// <summary>
        /// Gets the default AI configuration for the chat interface.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the configuration.</returns>
        [HttpGet("chat/config_defaults")]
        public async Task<IActionResult> GetChatConfigDefaults(CancellationToken cancellationToken)
        {
        var resp = await _svc.GetChatConfigDefaultsAsync(cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }
        */

        /// <summary>
        /// Processes a user's chat input to generate a playlist.
        /// </summary>
        /// <param name="payload">The request payload.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the response from the backend.</returns>
        [HttpPost("chat/playlist")]
        public async Task<IActionResult> PostChatPlaylist([FromBody] JsonElement payload, CancellationToken cancellationToken)
        {
            if (payload.ValueKind != JsonValueKind.Object)
            {
                return BadRequest("A JSON object is required.");
            }

            if (!User.IsInRole("Administrator") && payload.EnumerateObject().Any(p => _adminOnlyChatFields.Contains(p.Name)))
            {
                return StatusCode(StatusCodes.Status403Forbidden, "Only an administrator can change the AI provider, model or server URL.");
            }

            var json = JsonSerializer.Serialize(payload);
            var resp = await _svc.PostChatPlaylistAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Creates a new playlist from the chat interface.
        /// </summary>
        /// <param name="payload">The request payload.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the response from the backend.</returns>
        [HttpPost("chat/create_playlist")]
        public async Task<IActionResult> CreateChatPlaylist([FromBody] object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            var resp = await _svc.CreateChatPlaylistAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Forwards an alchemy request payload to the backend AudioMuse service.
        /// This endpoint preserves parameter names and forwards the JSON body 1:1.
        /// </summary>
        /// <param name="payload">The raw request payload (kept as object to preserve keys).</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the backend response.</returns>
        [HttpPost("alchemy")]
        public async Task<IActionResult> Alchemy([FromBody] object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            var resp = await _svc.AlchemyAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Searches for similar tracks using the Sem Grove semantic search.
        /// The request is forwarded 1:1. In the response "similarity" is replaced by "distance".
        /// </summary>
        /// <param name="payload">The raw request payload (kept as object to preserve keys).</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the backend response.</returns>
        [HttpPost("sem_grove/search")]
        public async Task<IActionResult> SemGroveSearch([FromBody] object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            using var resp = await _svc.SemGroveSearchAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                body = SimilarTrackSearch.EnrichResponseBody(body, SimilarityEngine.LyricsBySong) ?? body;
            }

            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Searches for tracks by lyrics text.
        /// This endpoint preserves parameter names and forwards the JSON body 1:1.
        /// </summary>
        /// <param name="payload">The raw request payload (kept as object to preserve keys).</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the backend response.</returns>
        [HttpPost("lyrics/search/text")]
        public async Task<IActionResult> LyricsSearchText([FromBody] object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            var resp = await _svc.LyricsSearchTextAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Searches for tracks near a seed track in the hyperbolic (Poincare) projection.
        /// The request is forwarded 1:1. In the response the raw Poincare distance moves to
        /// "hyperbolic_distance" and "distance" becomes d / (1 + d).
        /// </summary>
        /// <param name="payload">The raw request payload (kept as object to preserve keys).</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the backend response.</returns>
        [HttpPost("hyperbolic/similar")]
        public async Task<IActionResult> HyperbolicSimilar([FromBody] object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            using var resp = await _svc.HyperbolicSimilarAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                body = SimilarTrackSearch.EnrichResponseBody(body, SimilarityEngine.Hyperbolic) ?? body;
            }

            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Reorders a list of songs for a smart fade, so each one flows into the next, and says
        /// where to start and end each one. The first song stays first.
        /// This endpoint preserves parameter names and forwards the JSON body 1:1.
        /// </summary>
        /// <param name="payload">The raw request payload (kept as object to preserve keys).</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the backend response.</returns>
        [HttpPost("recording_search/smart_fade")]
        public async Task<IActionResult> SmartFade([FromBody] object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            using var resp = await _svc.SmartFadeAsync(json, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = body,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Plans a beat-matched transition between two songs at their smart fade points.
        /// The query parameters keep the backend names ("out" and "in") and the response is forwarded 1:1.
        /// </summary>
        /// <param name="from_id">The song that ends.</param>
        /// <param name="to_id">The song that starts.</param>
        /// <param name="out_seconds">The smart fade end of the first song, in seconds (query parameter "out").</param>
        /// <param name="in_seconds">The smart fade start of the next song, in seconds (query parameter "in").</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the transition plan.</returns>
        [HttpGet("recording_search/transition")]
        public async Task<IActionResult> GetSmartFadeTransition(
            [FromQuery] string from_id,
            [FromQuery] string to_id,
            [FromQuery(Name = "out")] double? out_seconds,
            [FromQuery(Name = "in")] double? in_seconds,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(from_id) || string.IsNullOrWhiteSpace(to_id) || out_seconds is null || in_seconds is null)
            {
                return BadRequest("from_id, to_id, out and in are required.");
            }

            using var resp = await _svc.GetSmartFadeTransitionAsync(from_id, to_id, out_seconds.Value, in_seconds.Value, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }

        /// <summary>
        /// Generates a sonic fingerprint for a user.
        /// </summary>
        /// <param name="jellyfin_user_identifier">The Jellyfin username or user ID.</param>
        /// <param name="jellyfin_token">The Jellyfin API token.</param>
        /// <param name="n">Optional number of results to return.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A <see cref="ContentResult"/> containing the sonic fingerprint tracks.</returns>
        [HttpGet("sonic_fingerprint/generate")]
        public async Task<IActionResult> GenerateSonicFingerprint(
            [FromQuery] string jellyfin_user_identifier,
            [FromQuery] string jellyfin_token,
            [FromQuery] int? n,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(jellyfin_user_identifier) || string.IsNullOrWhiteSpace(jellyfin_token))
            {
                return BadRequest("jellyfin_user_identifier and jellyfin_token are required.");
            }

            var resp = await _svc.GenerateSonicFingerprintAsync(jellyfin_user_identifier, jellyfin_token, n, cancellationToken).ConfigureAwait(false);
            var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return new ContentResult
            {
                Content = json,
                ContentType = "application/json",
                StatusCode = (int)resp.StatusCode
            };
        }
    }
}
