using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Plugin.AudioMuseAi.Services
{
    /// <summary>
    /// Concrete implementation of <see cref="IAudioMuseService"/>,
    /// handling all HTTP interactions with the AudioMuse backend.
    /// </summary>
    public class AudioMuseService : IAudioMuseService, IDisposable
    {
        private readonly HttpClient _http;
        private readonly string _serverName;
        private bool _disposed = false;

        /// <summary>
        /// Initializes a new instance of the <see cref="AudioMuseService"/> class.
        /// </summary>
        /// <param name="httpClientFactory">The HTTP client factory for creating properly configured clients.</param>
        public AudioMuseService(IHttpClientFactory httpClientFactory)
        {
            var config = Plugin.Instance?.Configuration;
            var backendUrl = !string.IsNullOrWhiteSpace(config?.BackendUrl)
                ? config.BackendUrl.TrimEnd('/')
                : new Configuration.PluginConfiguration().BackendUrl.TrimEnd('/');

            if (!Uri.IsWellFormedUriString(backendUrl, UriKind.Absolute))
            {
                throw new InvalidOperationException(
                    $"AudioMuseAI: BackendUrl is invalid ('{backendUrl}'). " +
                    "Please configure a valid absolute URL in Administration → Plugins → AudioMuse AI.");
            }

            _http = httpClientFactory.CreateClient();
            _http.BaseAddress = new Uri(backendUrl);

            var apiToken = config?.ApiToken;
            if (!string.IsNullOrWhiteSpace(apiToken))
            {
                _http.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiToken);
            }

            _serverName = config?.ServerName?.Trim() ?? string.Empty;
        }

        /// <summary>
        /// Appends the optional configured media server name as the 'server' query parameter
        /// (multi-server AudioMuse AI backends). Returns the URL unchanged when not configured,
        /// so the backend falls back to its default server.
        /// </summary>
        /// <param name="url">The relative request URL, with or without an existing query string.</param>
        /// <returns>The URL with the 'server' parameter appended when configured.</returns>
        private string WithServer(string url)
        {
            if (string.IsNullOrWhiteSpace(_serverName))
            {
                return url;
            }

            var separator = url.Contains('?', StringComparison.Ordinal) ? "&" : "?";
            return url + separator + "server=" + Uri.EscapeDataString(_serverName);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> HealthCheckAsync(CancellationToken cancellationToken)
        {
            return _http.GetAsync("/", cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetPlaylistsAsync(CancellationToken cancellationToken)
        {
            return _http.GetAsync("/api/playlists", cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> StartAnalysisAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync("/api/analysis/start", content, cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> StartClusteringAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync("/api/clustering/start", content, cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> SearchTracksAsync(string? title, string? artist, CancellationToken cancellationToken)
        {
            var query = new List<string>();
            if (!string.IsNullOrWhiteSpace(title))
            {
                query.Add($"title={Uri.EscapeDataString(title)}");
            }

            if (!string.IsNullOrWhiteSpace(artist))
            {
                query.Add($"artist={Uri.EscapeDataString(artist)}");
            }

            var url = "/api/search_tracks";
            if (query.Count > 0)
            {
                url += "?" + string.Join("&", query);
            }

            return _http.GetAsync(WithServer(url), cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> ClapSearchAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/api/clap/search"), content, cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetSimilarTracksAsync(string? item_id, string? title, string? artist, int n, string? eliminate_duplicates, CancellationToken cancellationToken)
        {
            var query = new List<string> { $"n={n}" };
            if (!string.IsNullOrWhiteSpace(item_id))
            {
                query.Add($"item_id={Uri.EscapeDataString(item_id)}");
            }
            else if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(artist))
            {
                query.Add($"title={Uri.EscapeDataString(title)}");
                query.Add($"artist={Uri.EscapeDataString(artist)}");
            }

            if (!string.IsNullOrWhiteSpace(eliminate_duplicates))
            {
                query.Add($"eliminate_duplicates={Uri.EscapeDataString(eliminate_duplicates.ToLowerInvariant())}");
            }

            var url = "/api/similar_tracks";
            if (query.Count > 1) // n is always present
            {
                url += "?" + string.Join("&", query);
            }

            return _http.GetAsync(WithServer(url), cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetSimilarArtistsAsync(string? artist, string? artist_id, int n, int? ef_search, bool? include_component_matches, CancellationToken cancellationToken)
        {
            var query = new List<string> { $"n={n}" };
            
            if (!string.IsNullOrWhiteSpace(artist_id))
            {
                query.Add($"artist_id={Uri.EscapeDataString(artist_id)}");
            }
            else if (!string.IsNullOrWhiteSpace(artist))
            {
                query.Add($"artist={Uri.EscapeDataString(artist)}");
            }

            if (ef_search.HasValue)
            {
                query.Add($"ef_search={ef_search.Value}");
            }

            if (include_component_matches.HasValue)
            {
                query.Add($"include_component_matches={include_component_matches.Value.ToString().ToLowerInvariant()}");
            }

            var url = "/api/similar_artists?" + string.Join("&", query);
            return _http.GetAsync(WithServer(url), cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetMaxDistanceAsync(string? item_id, CancellationToken cancellationToken)
        {
            var url = "/api/max_distance";
            if (!string.IsNullOrWhiteSpace(item_id))
            {
                url += "?item_id=" + Uri.EscapeDataString(item_id);
            }

            return _http.GetAsync(WithServer(url), cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> FindPathAsync(string start_song_id, string end_song_id, int? max_steps, CancellationToken cancellationToken)
        {
            var query = new List<string>
            {
                $"start_song_id={Uri.EscapeDataString(start_song_id)}",
                $"end_song_id={Uri.EscapeDataString(end_song_id)}"
            };

            if (max_steps.HasValue)
            {
                query.Add($"max_steps={max_steps.Value}");
            }

            var url = "/api/find_path?" + string.Join("&", query);
            return _http.GetAsync(WithServer(url), cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> CreatePlaylistAsync(string playlist_name, IEnumerable<string> track_ids, CancellationToken cancellationToken)
        {
            var payload = new
            {
                playlist_name,
                track_ids
            };
            var json = JsonSerializer.Serialize(payload);
            var content = new StringContent(json, Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/api/create_playlist"), content, cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetTaskStatusAsync(string task_id, CancellationToken cancellationToken)
        {
            return _http.GetAsync($"/api/status/{Uri.EscapeDataString(task_id)}", cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> CancelTaskAsync(string task_id, CancellationToken cancellationToken)
        {
            return _http.PostAsync($"/api/cancel/{Uri.EscapeDataString(task_id)}", null, cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> CancelAllTasksByTypeAsync(string task_type_prefix, CancellationToken cancellationToken)
        {
            return _http.PostAsync($"/api/cancel_all/{Uri.EscapeDataString(task_type_prefix)}", null, cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetLastTaskAsync(CancellationToken cancellationToken)
        {
            return _http.GetAsync("/api/last_task", cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetActiveTasksAsync(CancellationToken cancellationToken)
        {
            return _http.GetAsync("/api/active_tasks", cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetConfigAsync(CancellationToken cancellationToken)
        {
            return _http.GetAsync("/api/config", cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GetChatConfigDefaultsAsync(CancellationToken cancellationToken)
        {
            return _http.GetAsync("/chat/api/config_defaults", cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> PostChatPlaylistAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/chat/api/chatPlaylist"), content, cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> CreateChatPlaylistAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/chat/api/create_playlist"), content, cancellationToken);
        }

        /// <inheritdoc />
        public Task<HttpResponseMessage> GenerateSonicFingerprintAsync(string jellyfin_user_identifier, string? jellyfin_token, int? n, CancellationToken cancellationToken)
        {
            var query = new List<string>
            {
                $"jellyfin_user_identifier={Uri.EscapeDataString(jellyfin_user_identifier)}"
            };

            if (!string.IsNullOrWhiteSpace(jellyfin_token))
            {
                 query.Add($"jellyfin_token={Uri.EscapeDataString(jellyfin_token)}");
            }

            if (n.HasValue)
            {
                query.Add($"n={n.Value}");
            }

            var url = "/api/sonic_fingerprint/generate?" + string.Join("&", query);
            return _http.GetAsync(WithServer(url), cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> AlchemyAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/api/alchemy"), content, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> SemGroveSearchAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/api/sem_grove/search"), content, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> LyricsSearchTextAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/api/lyrics/search/text"), content, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> HyperbolicSimilarAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/api/hyperbolic/similar"), content, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> SmartFadeAsync(string jsonPayload, CancellationToken cancellationToken)
        {
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/api/recording_search/smart_fade"), content, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> GetSmartFadeTransitionAsync(string from_id, string to_id, double out_seconds, double in_seconds, CancellationToken cancellationToken)
        {
            // Seconds are formatted with the invariant culture: on a server with a comma
            // decimal separator (it-IT, de-DE...) "12,5" would be rejected by the backend.
            var query = new List<string>
            {
                $"from_id={Uri.EscapeDataString(from_id)}",
                $"to_id={Uri.EscapeDataString(to_id)}",
                $"out={out_seconds.ToString(CultureInfo.InvariantCulture)}",
                $"in={in_seconds.ToString(CultureInfo.InvariantCulture)}"
            };

            var url = "/api/recording_search/transition?" + string.Join("&", query);
            return _http.GetAsync(WithServer(url), cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> GetHyperbolicSimilarAsync(string item_id, int limit, CancellationToken cancellationToken)
        {
            var payload = new Dictionary<string, object>
            {
                ["item_id"] = item_id,
                ["mode"] = "similar",
                ["limit"] = limit
            };

            return HyperbolicSimilarAsync(JsonSerializer.Serialize(payload), cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> GetSemGroveSimilarAsync(string item_id, int limit, CancellationToken cancellationToken)
        {
            var payload = new Dictionary<string, object>
            {
                ["item_id"] = item_id,
                ["limit"] = limit
            };

            return SemGroveSearchAsync(JsonSerializer.Serialize(payload), cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> GetClapSimilarAsync(string item_id, int limit, CancellationToken cancellationToken)
        {
            var payload = new Dictionary<string, object>
            {
                ["item_id"] = item_id,
                ["limit"] = limit,
                ["eliminate_duplicates"] = true
            };

            var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            return _http.PostAsync(WithServer("/api/clap/search_by_song"), content, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<HttpResponseMessage> GetAlchemySimilarAsync(string item_id, int limit, double temperature, CancellationToken cancellationToken)
        {
            var payload = new Dictionary<string, object>
            {
                ["items"] = new[] { new Dictionary<string, string> { ["id"] = item_id, ["op"] = "ADD" } },
                ["n"] = limit,
                ["temperature"] = temperature
            };

            return AlchemyAsync(JsonSerializer.Serialize(payload), cancellationToken);
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases the unmanaged resources used by the <see cref="AudioMuseService"/> and optionally releases the managed resources.
        /// </summary>
        /// <param name="disposing">True to release both managed and unmanaged resources; false to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
            {
                return;
            }

            if (disposing)
            {
                _http.Dispose();
            }

            _disposed = true;
        }
    }
}
