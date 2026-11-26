using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.AgeBasedTags.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AgeBasedTags;

public class AgeTagService
{
	private sealed class ScanSessionLogger : IDisposable
	{
		private StreamWriter? _writer;

		private readonly object _gate = new object();

		public string FilePath { get; }

		public ScanSessionLogger(string dir, string scanName, ILogger logger)
		{
			Directory.CreateDirectory(dir);
			string value = DateTime.Now.ToString("yyyyMMdd_HHmmss");
			FilePath = Path.Combine(dir, $"AgeBasedTags_{scanName}_{value}.txt");
			try
			{
				_writer = new StreamWriter(File.Open(FilePath, FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
				{
					AutoFlush = true
				};
			}
			catch (Exception exception)
			{
				logger.LogError(exception, "AgeBasedTags: unable to create scan log file at {Path}", FilePath);
				_writer = null;
			}
		}

		public void WriteLine(string line)
		{
			lock (_gate)
			{
				_writer?.WriteLine(line);
			}
		}

		public void Dispose()
		{
			lock (_gate)
			{
				_writer?.Dispose();
				_writer = null;
			}
		}
	}

	private sealed class MappingRoot
	{
		private sealed class MappingRootWire
		{
			public Dictionary<string, bool>? GlobalExclude { get; set; }

			public Dictionary<string, CountryMappingWire>? Countries { get; set; }
		}

		private sealed class CountryMappingWire
		{
			public Dictionary<string, bool>? Exclude { get; set; }

			public Dictionary<string, int>? Map { get; set; }
		}

		public Dictionary<string, bool> GlobalExclude { get; init; } = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

		public Dictionary<string, CountryMapping> Countries { get; init; } = new Dictionary<string, CountryMapping>(StringComparer.OrdinalIgnoreCase);

		public static MappingRoot TryParse(string json, ILogger logger)
		{
			try
			{
				if (string.IsNullOrWhiteSpace(json))
				{
					throw new InvalidOperationException("Empty mapping.");
				}
				JsonSerializerOptions options = new JsonSerializerOptions
				{
					PropertyNameCaseInsensitive = true
				};
				MappingRootWire mappingRootWire = JsonSerializer.Deserialize<MappingRootWire>(json, options) ?? new MappingRootWire();
				MappingRoot mappingRoot = new MappingRoot
				{
					GlobalExclude = new Dictionary<string, bool>(mappingRootWire.GlobalExclude ?? new Dictionary<string, bool>(), StringComparer.OrdinalIgnoreCase),
					Countries = new Dictionary<string, CountryMapping>(StringComparer.OrdinalIgnoreCase)
				};
				if (mappingRootWire.Countries != null)
				{
					foreach (KeyValuePair<string, CountryMappingWire> country in mappingRootWire.Countries)
					{
						CountryMapping value = new CountryMapping
						{
							Exclude = new Dictionary<string, bool>(country.Value?.Exclude ?? new Dictionary<string, bool>(), StringComparer.OrdinalIgnoreCase),
							Map = new Dictionary<string, int>(country.Value?.Map ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase)
						};
						mappingRoot.Countries[country.Key.ToUpperInvariant()] = value;
					}
				}
				if (mappingRoot.Countries.Count == 0) throw new InvalidOperationException("Mapping has no countries.");
				return mappingRoot;
			}
			catch (Exception exception)
			{
				throw new InvalidOperationException("Invalid age mapping; no tags changed.", exception);
			}
		}

		public bool IsExcludedGlobal(string rating)
		{
			foreach (string item in CandidateKeys(rating))
			{
				if (GlobalExclude.TryGetValue(item, out var value) && value)
				{
					return true;
				}
			}
			return false;
		}

		public bool IsExcluded(string country, string rating)
		{
			if (!Countries.TryGetValue(country, out var value))
			{
				return false;
			}
			foreach (string item in CandidateKeys(rating))
			{
				if (value.Exclude.TryGetValue(item, out var value2) && value2)
				{
					return true;
				}
			}
			return false;
		}

		public bool TryResolveAge(string country, string rating, out int age)
		{
			age = 0;
			if (!Countries.TryGetValue(country, out var value))
			{
				return false;
			}
			foreach (string item in CandidateKeys(rating))
			{
				if (value.Map.TryGetValue(item, out age) && age >= 0 && age <= 21)
				{
					return true;
				}
			}
			return false;
		}

		private static IEnumerable<string> CandidateKeys(string rating)
		{
			string r = (rating ?? string.Empty).Trim();
			yield return r;
			yield return r.ToUpperInvariant();
			string noSpaces = r.Replace(" ", string.Empty, StringComparison.Ordinal);
			if (!string.Equals(noSpaces, r, StringComparison.Ordinal))
			{
				yield return noSpaces;
				yield return noSpaces.ToUpperInvariant();
			}
		}
	}

	private sealed class CountryMapping
	{
		public Dictionary<string, bool> Exclude { get; init; } = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

		public Dictionary<string, int> Map { get; init; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
	}

	private static readonly HttpClient SharedHttp = new HttpClient
	{
		BaseAddress = new Uri("https://api.themoviedb.org/3/"),
		Timeout = TimeSpan.FromSeconds(20)
	};

	private static readonly ConcurrentDictionary<Guid, byte> Writing = new();
	internal static bool IsWriting(Guid id) => Writing.ContainsKey(id);
	private readonly ILibraryManager _libraryManager;
	private readonly HttpClient _http;

	private readonly ILogger<AgeTagService> _logger;

	public AgeTagService(ILibraryManager libraryManager, ILogger<AgeTagService> logger, HttpClient? httpClient = null)
	{
		_libraryManager = libraryManager;
		_http = httpClient ?? SharedHttp;
		_logger = logger;
	}

	public Task ScanAllAsync(IProgress<double>? progress, CancellationToken cancellationToken)
	{
		return ScanInternalAsync("Full", progress, forceRetag: true, cancellationToken);
	}

	public Task ScanAutoAsync(IProgress<double>? progress, CancellationToken cancellationToken)
	{
		return ScanInternalAsync("Auto", progress, forceRetag: false, cancellationToken);
	}

	private async Task ScanInternalAsync(string scanName, IProgress<double>? progress, bool forceRetag, CancellationToken cancellationToken)
	{
		List<BaseItem> items = GetAllTargetItems().ToList();
		int total = Math.Max(items.Count, 1);
		var config = Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Plugin not initialized.");
		MappingRoot.TryParse(config.AgeCertificationMappingJson, _logger);
		if (string.IsNullOrWhiteSpace(config.TmdbApiKey)) throw new InvalidOperationException("TMDB API key is missing.");
		string dir = Path.Combine(GetPluginFolder(), "scanlogs");
		using ScanSessionLogger scanLog = new ScanSessionLogger(dir, scanName, _logger);
		scanLog.WriteLine("AgeBasedTags scan: " + scanName);
		scanLog.WriteLine($"Started: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
		scanLog.WriteLine($"ForceRetag: {forceRetag}; DryRun: {config.DryRun}");
		scanLog.WriteLine(new string('-', 110));
		int changedCount = 0;
		int sameCount = 0;
		for (int i = 0; i < items.Count; i++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var tuple = await ProcessItemInternalAsync(items[i], forceRetag, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			scanLog.WriteLine(tuple.Item1);
			bool parentRaised = false;
			if (tuple.ProposedTag != null && items[i] is Series series)
				parentRaised = await SyncDescendantsAsync(series, tuple.ProposedTag, cancellationToken).ConfigureAwait(false);
			if (tuple.Item2 || parentRaised)
			{
				changedCount++;
				_logger.LogInformation("{Line}", tuple.Item1);
			}
			else
			{
				sameCount++;
				_logger.LogDebug("{Line}", tuple.Item1);
			}
			progress?.Report((double)(i + 1) * 100.0 / (double)total);
		}
		scanLog.WriteLine(new string('-', 110));
		scanLog.WriteLine($"Summary: total={items.Count} changed={changedCount} same={sameCount}");
		scanLog.WriteLine($"Finished: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
		_logger.LogInformation("AgeBasedTags: scan file written to: {Path}", scanLog.FilePath);
	}

	private IEnumerable<BaseItem> GetAllTargetItems()
	{
		InternalItemsQuery val = new InternalItemsQuery();
		val.IncludeItemTypes = new BaseItemKind[2]
		{
			BaseItemKind.Movie,
			BaseItemKind.Series
		};
		InternalItemsQuery val2 = val;
		HashSet<Guid> seen = new HashSet<Guid>();
		foreach (BaseItem item in _libraryManager.GetItemList(val2))
		{
			if (item != null && seen.Add(item.Id))
			{
				yield return item;
			}
		}
	}

	public async Task TagOneAsync(BaseItem item, bool forceRetag, string scanName, CancellationToken cancellationToken)
	{
		string dir = Path.Combine(GetPluginFolder(), "scanlogs");
		using ScanSessionLogger scanLog = new ScanSessionLogger(dir, scanName, _logger);
		scanLog.WriteLine("AgeBasedTags scan: " + scanName);
		scanLog.WriteLine($"Started: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
		scanLog.WriteLine(new string('-', 110));
		var tuple = await ProcessItemInternalAsync(item, forceRetag, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		scanLog.WriteLine(tuple.Item1);
		if (tuple.ProposedTag != null && item is Series series)
			await SyncDescendantsAsync(series, tuple.ProposedTag, cancellationToken).ConfigureAwait(false);
		scanLog.WriteLine(new string('-', 110));
		scanLog.WriteLine($"Finished: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
		if (tuple.Item2)
		{
			_logger.LogInformation("{Line}", tuple.Item1);
		}
		else
		{
			_logger.LogDebug("{Line}", tuple.Item1);
		}
		_logger.LogInformation("AgeBasedTags: scan file written to: {Path}", scanLog.FilePath);
	}

	private async Task<(string Line, bool Changed, string? ProposedTag)> ProcessItemInternalAsync(BaseItem item, bool forceRetag, CancellationToken cancellationToken)
	{
		if (item == null)
		{
			return (Line: "❌ item=null", Changed: false, ProposedTag: null);
		}
		PluginConfiguration config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
		string tagPrefix = (string.IsNullOrWhiteSpace(config.TagPrefix) ? "AGE+" : config.TagPrefix.Trim());
		Guid jfId = item.Id;
		(bool, int?) tuple = TryGetTmdbId(item);
		bool isMovie = tuple.Item1;
		int? tmdbId = tuple.Item2;
		string tmdbStr = tmdbId?.ToString() ?? "-";
		(string, string) logNameAndYear = GetLogNameAndYear(item);
		string? name = logNameAndYear.Item1;
		string year = logNameAndYear.Item2;
		string text = GetCurrentAgeTag(item, tagPrefix) ?? "-";
		if (string.IsNullOrWhiteSpace(config.TmdbApiKey))
		{
			return (Line: $"\ud83d\udff0 {FormatHeader(item)} | JFId={jfId} | Name=\"{name}\" | Year={year} | TMDb={tmdbStr} | Rating=\"-\" | Country=- | OldTag=\"{text}\" | NewTag=\"{text}\" | Note=\"NoApiKey\"", Changed: false, ProposedTag: null);
		}
		if (!forceRetag && text != "-" && !text.EndsWith("NotFound", StringComparison.OrdinalIgnoreCase))
		{
			return (Line: $"\ud83d\udff0 {FormatHeader(item)} | JFId={jfId} | Name=\"{name}\" | Year={year} | TMDb={tmdbStr} | Rating=\"-\" | Country=- | OldTag=\"{text}\" | NewTag=\"{text}\" | Note=\"SkipAlreadyTagged\"", Changed: false, ProposedTag: text);
		}
		MappingRoot mapping = MappingRoot.TryParse(config.AgeCertificationMappingJson, _logger);
		List<string> countryOrder = ParseCountries(config.CountryPriorityCsv);
		string? usedCountry = null;
		string? usedRating = null;
		string? firstCountry = null;
		string? firstRating = null;
		string note = "-";
		string value;
		if (!tmdbId.HasValue)
		{
			value = "NotFound";
			note = "NoTMDbIdInJellyfin";
		}
		else
		{
			int? resolvedAge = null;
			var certifications = await FetchCertificationsAsync(config.TmdbApiKey, tmdbId.Value, isMovie, cancellationToken).ConfigureAwait(false);
			foreach (string country in countryOrder)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (!certifications.TryGetValue(country, out var ratings)) continue;
				foreach (var rating in ratings)
				{
					firstRating ??= rating; firstCountry ??= country;
					if (!mapping.IsExcludedGlobal(rating) && !mapping.IsExcluded(country, rating)
						&& mapping.TryResolveAge(country, rating, out var age)
						&& (!resolvedAge.HasValue || age > resolvedAge.Value))
					{
						resolvedAge = age; usedCountry = country; usedRating = rating;
					}
				}
				if (resolvedAge.HasValue) break;
			}
			if (!resolvedAge.HasValue)
			{
				value = "NotFound";
				if (firstRating != null && firstCountry != null)
				{
					usedCountry = firstCountry;
					usedRating = firstRating;
					note = ((mapping.IsExcludedGlobal(firstRating) || mapping.IsExcluded(firstCountry, firstRating)) ? "ExcludedOrGlobalExcluded" : "NoMappingForRating");
				}
				else
				{
					note = "NoRatingFromTMDb";
				}
			}
			else
			{
				value = resolvedAge.Value.ToString();
			}
		}
		if (!config.AllowAgeDecrease && int.TryParse(value, out var proposedAge))
		{
			var previousAges = (item.Tags ?? Array.Empty<string>()).Where(t => IsAgeTag(t, tagPrefix))
				.Select(t => int.TryParse(t.Substring(tagPrefix.Length), out var age) ? age : -1);
			var previousAge = previousAges.DefaultIfEmpty(-1).Max();
			if (previousAge > proposedAge) { note = $"KeptHigherAge;TMDBProposed={proposedAge}"; value = previousAge.ToString(); }
		}
		var tuple2 = await SetAgeTagAsync(item, value, tagPrefix, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		string value2 = (tuple2.Item1 ? "\ud83d\udd04" : "\ud83d\udff0");
		string value3 = (string.IsNullOrWhiteSpace(usedRating) ? "-" : usedRating);
		string value4 = (string.IsNullOrWhiteSpace(usedCountry) ? "-" : usedCountry);
		string value5 = ((countryOrder.Count == 0) ? "-" : string.Join(",", countryOrder));
		string value6 = ((value == "NotFound" || note != "-") ? $" | Tried=\"{value5}\" | Note=\"{note}\"" : string.Empty);
		return (Line: $"{value2} {FormatHeader(item)} | JFId={jfId} | Name=\"{name}\" | Year={year} | TMDb={tmdbStr} | Rating=\"{value3}\" | Country={value4} | OldTag=\"{tuple2.Item2 ?? "-"}\" | NewTag=\"{tuple2.Item3}\"{value6}", Changed: tuple2.Item1, ProposedTag: tuple2.Item3);
	}

	private static string FormatHeader(BaseItem item)
	{
		string text = ((item is Movie) ? "Movie" : ((item is Series) ? "TV" : ((item is Episode) ? "Episode" : ((object)item).GetType().Name)));
		return "[" + text + "]";
	}

	private static List<string> ParseCountries(string csv)
	{
		return (from x in (csv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			select x.ToUpperInvariant() into x
			where x.Length == 2
			select x).Distinct<string>(StringComparer.OrdinalIgnoreCase).ToList();
	}

	private (bool isMovie, int? tmdbId) TryGetTmdbId(BaseItem item)
	{
		var val = item as Movie;
		if (val != null)
		{
			return (isMovie: true, tmdbId: TryGetTmdbIdFromProviderIds(val));
		}
		var val2 = item as Series;
		if (val2 != null)
		{
			return (isMovie: false, tmdbId: TryGetTmdbIdFromProviderIds(val2));
		}
		return (isMovie: true, tmdbId: TryGetTmdbIdFromProviderIds(item));
	}

	private static int? TryGetTmdbIdFromProviderIds(BaseItem item)
	{
		if (item.ProviderIds == null)
		{
			return null;
		}
		if (item.ProviderIds.TryGetValue("Tmdb", out var value) && int.TryParse(value, out var result))
		{
			return result;
		}
		if (item.ProviderIds.TryGetValue("TMDb", out var value2) && int.TryParse(value2, out var result2))
		{
			return result2;
		}
		return null;
	}

	internal static bool IsAgeTag(string tag, string tagPrefix)
	{
		if (string.IsNullOrWhiteSpace(tag) || !tag.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase)) return false;
		var suffix = tag.Substring(tagPrefix.Length);
		return suffix.Equals("NotFound", StringComparison.OrdinalIgnoreCase)
			|| (suffix.Length > 0 && suffix.All(char.IsAsciiDigit) && int.TryParse(suffix, out var age) && age <= 21);
	}

	private static string? GetCurrentAgeTag(BaseItem item, string tagPrefix)
	{
		return (item.Tags ?? Array.Empty<string>()).FirstOrDefault((string t) => IsAgeTag(t, tagPrefix));
	}

	private async Task<(bool changed, string? oldTag, string newTag)> SetAgeTagAsync(BaseItem item, string value, string tagPrefix, CancellationToken cancellationToken)
	{
		tagPrefix = (string.IsNullOrWhiteSpace(tagPrefix) ? "AGE+" : tagPrefix.Trim());
		string newTag = tagPrefix + value;
		List<string> list = (item.Tags ?? Array.Empty<string>()).ToList();
		List<string> list2 = list.Where((string t) => IsAgeTag(t, tagPrefix)).ToList();
		string? oldTag = list2.FirstOrDefault();
		if (list2.Count == 1 && string.Equals(list2[0], newTag, StringComparison.OrdinalIgnoreCase))
		{
			return (changed: false, oldTag: oldTag, newTag: newTag);
		}
		list.RemoveAll((string t) => IsAgeTag(t, tagPrefix));
		list.Add(newTag);
		if (Plugin.Instance?.Configuration.DryRun == true) return (false, oldTag, newTag);
		item.Tags = list.Distinct<string>(StringComparer.OrdinalIgnoreCase).ToArray();
		Writing.TryAdd(item.Id, 0);
		try { await _libraryManager.UpdateItemAsync(item, item, (ItemUpdateType)16, cancellationToken).ConfigureAwait(false); }
		finally { Writing.TryRemove(item.Id, out _); }
		return (changed: true, oldTag: oldTag, newTag: newTag);
	}

	private async Task<bool> SyncDescendantsAsync(Series series, string parentTag, CancellationToken ct)
	{
		var config = Plugin.Instance!.Configuration;
		var prefix = string.IsNullOrWhiteSpace(config.TagPrefix) ? "AGE+" : config.TagPrefix.Trim();
		if (!IsAgeTag(parentTag, prefix)) throw new InvalidOperationException("Invalid parent tag.");
		var parentValue = parentTag.Substring(prefix.Length);
		var children = _libraryManager.GetItemList(new InternalItemsQuery
		{
			ParentId = series.Id, Recursive = true,
			IncludeItemTypes = new[] { BaseItemKind.Season, BaseItemKind.Episode }
		});
		bool parentRaised = false;
		if (!config.AllowAgeDecrease && int.TryParse(parentValue, out var originalAge))
		{
			var floor = children.SelectMany(c => c.Tags ?? Array.Empty<string>())
				.Where(t => IsAgeTag(t, prefix)).Select(t => int.TryParse(t.Substring(prefix.Length), out var age) ? age : -1)
				.DefaultIfEmpty(originalAge).Max();
			if (floor > originalAge)
			{
				parentValue = floor.ToString();
				var raised = await SetAgeTagAsync(series, parentValue, prefix, ct).ConfigureAwait(false);
				parentRaised = raised.changed;
				_logger.LogInformation("AgeBasedTags: series={Id} raised to descendant age={Age}; dryRun={DryRun}", series.Id, floor, config.DryRun);
			}
		}
		int changed = 0;
		foreach (var child in children)
		{
			ct.ThrowIfCancellationRequested();
			var value = parentValue;
			if (!config.AllowAgeDecrease && int.TryParse(parentValue, out var parentAge))
			{
				var previous = (child.Tags ?? Array.Empty<string>()).Where(t => IsAgeTag(t, prefix))
					.Select(t => int.TryParse(t.Substring(prefix.Length), out var age) ? age : -1).DefaultIfEmpty(-1).Max();
				value = Math.Max(parentAge, previous).ToString();
			}
			var result = await SetAgeTagAsync(child, value, prefix, ct).ConfigureAwait(false);
			if (result.changed) changed++;
		}
		_logger.LogInformation("AgeBasedTags: descendants series={Id}, inspected={Total}, changed={Changed}, dryRun={DryRun}", series.Id, children.Count, changed, config.DryRun);
		return parentRaised;
	}

	private (string name, string year) GetLogNameAndYear(BaseItem item)
	{
		return (name: item.Name ?? "(sans titre)", year: item.ProductionYear?.ToString() ?? "?");
	}

	private async Task<Dictionary<string, List<string>>> FetchCertificationsAsync(string apiKey, int tmdbId, bool movie, CancellationToken ct)
	{
		var endpoint = movie ? $"movie/{tmdbId}/release_dates" : $"tv/{tmdbId}/content_ratings";
		using var response = await _http.GetAsync("https://api.themoviedb.org/3/" + endpoint + "?api_key=" + Uri.EscapeDataString(apiKey), ct).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode)
			throw new HttpRequestException($"TMDB returned HTTP {(int)response.StatusCode}; tags unchanged.", null, response.StatusCode);
		await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
		using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
		if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
			throw new InvalidDataException("TMDB response has no results array; tags unchanged.");
		var output = new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
		foreach (var entry in results.EnumerateArray())
		{
			var country = entry.GetProperty("iso_3166_1").GetString();
			if (string.IsNullOrWhiteSpace(country)) throw new InvalidDataException("Missing certification country.");
			if (!output.TryGetValue(country, out var ratings)) output[country] = ratings = new List<string>();
			if (movie)
			{
				foreach (var release in entry.GetProperty("release_dates").EnumerateArray())
				{
					var rating = release.GetProperty("certification").GetString();
					if (!string.IsNullOrWhiteSpace(rating)) ratings.Add(rating.Trim());
				}
			}
			else
			{
				var rating = entry.GetProperty("rating").GetString();
				if (!string.IsNullOrWhiteSpace(rating)) ratings.Add(rating.Trim());
			}
		}
		return output;
	}

	private static string GetPluginFolder()
	{
		try
		{
			string? directoryName = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
			if (!string.IsNullOrWhiteSpace(directoryName))
			{
				return directoryName;
			}
		}
		catch
		{
		}
		return AppContext.BaseDirectory;
	}
}
