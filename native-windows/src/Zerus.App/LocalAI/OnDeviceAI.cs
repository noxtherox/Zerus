using System.Runtime.InteropServices;
using Microsoft.Windows.AI;
using Microsoft.Windows.AI.Text;
using Zerus.Core.LocalAI;

namespace Zerus.App.LocalAI;

/// <summary>Where on-device AI stands on this PC.</summary>
internal enum OnDeviceAIState
{
    /// <summary>Ask, summaries and edits are available.</summary>
    Ready,
    /// <summary>The PC supports the Windows language model but it isn't installed yet.</summary>
    NotInstalled,
    /// <summary>This copy of Zerus has no package identity (the sparse package isn't registered).</summary>
    NotRegistered,
    /// <summary>Turned off in Windows Settings.</summary>
    DisabledByUser,
    /// <summary>The PC can't run the model (no NPU or supported GPU, policy, region, OS).</summary>
    Unsupported,
}

/// <summary>
/// On-device AI on Windows (macOS <c>NativeLocalAI</c>). The Mac runs
/// downloaded MLX models; Windows uses the system language model from the
/// Windows AI APIs (<c>Microsoft.Windows.AI.Text.LanguageModel</c>, Phi
/// Silica), which runs on a Copilot+ PC's NPU or a supported GPU. Those APIs
/// need package identity with the <c>systemAIModels</c> capability, which
/// this unpackaged app gets only from its registered sparse package
/// (<c>native-windows/packaging/sparse</c>). Everything is gated on
/// <see cref="Check"/>, like the Mac gates on <c>canGenerate</c>.
/// UI tests set <c>ZERUS_TEST_LOCAL_AI</c> to <c>ready</c> (a scripted
/// model, see <see cref="TestModel"/>) or to a state name.
/// </summary>
internal static class OnDeviceAI
{
    private static LanguageModel? _model;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static (OnDeviceAIState State, string? Limitation) Check()
    {
        if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_LOCAL_AI") is { Length: > 0 } test)
        {
            var state = _testInstalled ? OnDeviceAIState.Ready : Enum.TryParse<OnDeviceAIState>(test, ignoreCase: true, out var parsed) ? parsed : OnDeviceAIState.NotRegistered;
            return (state, Limitation(state));
        }
        if (!HasPackageIdentity()) return (OnDeviceAIState.NotRegistered, Limitation(OnDeviceAIState.NotRegistered));
        try
        {
            var state = LanguageModel.GetReadyState() switch
            {
                AIFeatureReadyState.Ready => OnDeviceAIState.Ready,
                AIFeatureReadyState.NotReady => OnDeviceAIState.NotInstalled,
                AIFeatureReadyState.DisabledByUser => OnDeviceAIState.DisabledByUser,
                AIFeatureReadyState.CapabilityMissing => OnDeviceAIState.NotRegistered,
                _ => OnDeviceAIState.Unsupported,
            };
            return (state, Limitation(state));
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException or TypeLoadException or NotSupportedException or ArgumentException)
        {
            App.Log(error);
            return (OnDeviceAIState.Unsupported, Limitation(OnDeviceAIState.Unsupported));
        }
    }

    public static bool CanGenerate => Check().State == OnDeviceAIState.Ready;

    private static (DateTime At, bool Ready) _cached;

    /// <summary><see cref="CanGenerate"/>, re-checked at most every 10 seconds (search runs it per keystroke).</summary>
    public static bool CanGenerateCached
    {
        get
        {
            if (DateTime.UtcNow - _cached.At > TimeSpan.FromSeconds(10)) _cached = (DateTime.UtcNow, CanGenerate);
            return _cached.Ready;
        }
    }

    /// <summary>The Mac's limitation wording, adapted to Windows' model.</summary>
    public static string? Limitation(OnDeviceAIState state) => state switch
    {
        OnDeviceAIState.Ready => null,
        OnDeviceAIState.NotInstalled => "On-device AI isn't set up. Download the Windows language model in On-device AI settings.",
        OnDeviceAIState.NotRegistered => "On-device AI isn't available in this copy of Zerus. It uses the Windows language model, which needs Zerus to be registered with Windows. Keyword search stays available.",
        OnDeviceAIState.DisabledByUser => "On-device AI is turned off in Windows Settings (Privacy & security › Text and image generation). Keyword search stays available.",
        _ => "On-device AI isn't supported on this device. Keyword search stays available.",
    };

    private static CancellationTokenSource? _install;
    private static bool _testInstalled;

    /// <summary>Whether a model download started here is running.</summary>
    public static bool Downloading => _install is not null;

    /// <summary>The running download's progress (0–1), when Windows reports it.</summary>
    public static double? DownloadProgress { get; private set; }

    /// <summary>The last download's failure (macOS downloadIssue).</summary>
    public static string? DownloadIssue { get; private set; }

    /// <summary>Raised on the UI thread when the download starts, progresses or ends.</summary>
    public static event Action? DownloadChanged;

    /// <summary>Installs the language model through Windows Update (after the
    /// user agreed), reporting progress; <see cref="CancelDownload"/> stops it.
    /// UI tests (<c>ZERUS_TEST_LOCAL_AI=NotInstalled</c>) get a scripted
    /// eight-second download that leaves the model ready.</summary>
    public static async Task InstallAsync()
    {
        if (_install is not null) return;
        var cancellation = _install = new CancellationTokenSource();
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        void Raise() => DownloadChanged?.Invoke();
        void Progress(double value)
        {
            var fraction = Math.Clamp(value > 1 ? value / 100 : value, 0, 1);
            dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
            {
                if (!ReferenceEquals(_install, cancellation)) return;
                DownloadProgress = fraction;
                Raise();
            });
        }
        DownloadIssue = null;
        DownloadProgress = null;
        Raise();
        try
        {
            if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_LOCAL_AI") is { Length: > 0 })
            {
                for (var step = 1; step <= 16; step++)
                {
                    await Task.Delay(500, cancellation.Token);
                    Progress(step / 16.0);
                }
                _testInstalled = true;
            }
            else
            {
                var result = await LanguageModel.EnsureReadyAsync().AsTask(cancellation.Token, new Progress<double>(Progress));
                if (result.Status != AIFeatureReadyResultState.Success)
                {
                    DownloadIssue = result.ErrorDisplayText is { Length: > 0 } text ? text : "The language model couldn't be installed. Try again later.";
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            DownloadIssue = error.Message;
        }
        finally
        {
            _install = null;
            DownloadProgress = null;
            _cached = default;
            cancellation.Dispose();
            Raise();
        }
    }

    /// <summary>Cancel Download: stops the request started here.</summary>
    public static void CancelDownload()
    {
        try
        {
            _install?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>The model for the pipelines (a scripted one under UI tests).</summary>
    public static ILocalLanguageModel Model() =>
        App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_LOCAL_AI") is { Length: > 0 } ? new TestModel() : new WindowsModel();

    private sealed class WindowsModel : ILocalLanguageModel
    {
        public async Task<string> GenerateAsync(string system, string user, string? schema, CancellationToken cancellation)
        {
            await Gate.WaitAsync(cancellation);
            try
            {
                _model ??= await LanguageModel.CreateAsync();
                var prompt = system + "\n\n" + user;
                if (schema is null)
                {
                    var operation = _model.GenerateResponseAsync(prompt);
                    using var registration = cancellation.Register(operation.Cancel);
                    var result = await operation;
                    cancellation.ThrowIfCancellationRequested();
                    return result.Status == LanguageModelResponseStatus.Complete ? result.Text : throw Failure(result.Status.ToString());
                }
                else
                {
                    // Constrained to the schema, like the Mac's grammar-constrained MLX decoding.
                    var operation = _model.GenerateStructuredJsonResponseAsync(prompt, schema);
                    using var registration = cancellation.Register(operation.Cancel);
                    var result = await operation;
                    cancellation.ThrowIfCancellationRequested();
                    return result.Status == GenerateStructuredJsonResponseStatus.Complete ? result.Text
                        : result.Status == GenerateStructuredJsonResponseStatus.CompleteWithInvalidStructure ? throw LocalAIException.InvalidOutput()
                        : throw Failure(result.Status.ToString());
                }
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                throw new LocalAIException("The on-device model couldn't answer: " + error.Message);
            }
            finally
            {
                Gate.Release();
            }
        }

    }

    private static LocalAIException Failure(string status) => new(status switch
    {
        "PromptLargerThanContext" => "The note is too long for the on-device model. Try a shorter note or selection.",
        "BlockedByPolicy" or "PromptBlockedByContentModeration" or "ResponseBlockedByContentModeration" => "The on-device model declined this request. Try rephrasing.",
        "UnsupportedLanguage" or "LanguageMismatch" => "The on-device model doesn't support this language yet.",
        _ => "The on-device model couldn't answer (" + status + "). Try again.",
    });

    /// <summary>
    /// The embedder for the semantic index (macOS: EmbeddingGemma through
    /// MLX): the Windows language model's embedding vectors
    /// (<c>LanguageModel.GenerateEmbeddingVectors</c>), identified by its
    /// vector space so a model update rebuilds the index. A word-hashing
    /// embedder under UI tests.
    /// </summary>
    public static async Task<ILocalEmbedding> EmbedderAsync()
    {
        if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_LOCAL_AI") is { Length: > 0 }) return new TestEmbedding();
        await Gate.WaitAsync();
        try
        {
            _model ??= await LanguageModel.CreateAsync();
            return new WindowsEmbedding("windows-language-model:" + _model.GetVectorSpaceId().ToString("N"));
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            throw new LocalAIException("The on-device model couldn't build the search index: " + error.Message);
        }
        finally
        {
            Gate.Release();
        }
    }

    private sealed class WindowsEmbedding(string modelId) : ILocalEmbedding
    {
        public string ModelId => modelId;

        public async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellation)
        {
            await Gate.WaitAsync(cancellation);
            try
            {
                _model ??= await LanguageModel.CreateAsync();
                var model = _model;
                var vectors = new float[texts.Count][];
                for (var i = 0; i < texts.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var text = texts[i];
                    var result = await Task.Run(() => model.GenerateEmbeddingVectors(text), cancellation);
                    if (result.Status != LanguageModelResponseStatus.Complete || result.EmbeddingVectors.Count == 0) throw Failure(result.Status.ToString());
                    // Long text can come back as several vectors: average them.
                    float[]? sum = null;
                    foreach (var vector in result.EmbeddingVectors)
                    {
                        var values = new float[vector.Size];
                        vector.GetValues(values);
                        sum ??= new float[values.Length];
                        for (var j = 0; j < Math.Min(sum.Length, values.Length); j++) sum[j] += values[j];
                    }
                    vectors[i] = sum!;
                }
                return vectors;
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                throw new LocalAIException("The on-device model couldn't index a note: " + error.Message);
            }
            finally
            {
                Gate.Release();
            }
        }
    }

    /// <summary>UI tests: bag-of-words vectors, so related notes rank first.</summary>
    private sealed class TestEmbedding : ILocalEmbedding
    {
        public string ModelId => "test-embedding";

        public async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellation)
        {
            await Task.Delay(150, cancellation);
            return texts.Select(text =>
            {
                var vector = new float[128];
                foreach (var token in LocalAIText.Tokens(text.Split(": ", 3)[^1]))
                {
                    // Short and common words would dominate a bag of words.
                    if (token.Length <= 3 || CommonWords.Contains(token)) continue;
                    vector[(int)((uint)StableHash(token) % 128)] += 1;
                }
                return vector;
            }).ToArray();
        }

        private static readonly HashSet<string> CommonWords = new(StringComparer.Ordinal)
        {
            "when", "what", "where", "which", "have", "with", "this", "that", "from", "your", "about", "there", "then", "will", "were",
        };

        private static int StableHash(string token)
        {
            unchecked
            {
                var hash = 17;
                foreach (var c in token) hash = (hash * 31) + c;
                return hash;
            }
        }
    }

    /// <summary>UI tests: deterministic replies chosen from the prompt.</summary>
    private sealed class TestModel : ILocalLanguageModel
    {
        public async Task<string> GenerateAsync(string system, string user, string? schema, CancellationToken cancellation)
        {
            await Task.Delay(300, cancellation);
            if (schema is null) return "Test summary of the note.";
            if (schema.Contains("\"intent\"", StringComparison.Ordinal))
            {
                return user.StartsWith("Summarize", StringComparison.OrdinalIgnoreCase) ? "{\"intent\":\"summarize\"}"
                    : user.StartsWith("Change", StringComparison.OrdinalIgnoreCase) ? "{\"intent\":\"edit\"}"
                    : "{\"intent\":\"ask\"}";
            }
            if (schema.Contains("\"evidence\"", StringComparison.Ordinal))
            {
                var id = user.Split("<note id=\"", 2) is [_, var rest] ? rest[..rest.IndexOf('"', StringComparison.Ordinal)] : "n1";
                var line = user.Split('\n').FirstOrDefault(text => text.StartsWith("Launch", StringComparison.Ordinal)) ?? string.Empty;
                return "{\"evidence\":[" + Json(line) + "],\"answer\":\"Test answer.\",\"found\":" + (line.Length > 0 ? "true" : "false") + ",\"sources\":[" + Json(id) + "]}";
            }
            if (schema.Contains("\"edits\"", StringComparison.Ordinal))
            {
                var first = user.Split('\n').FirstOrDefault(text => text.StartsWith("# ", StringComparison.Ordinal)) ?? "# ";
                first = first.TrimEnd((char)13);
                return "{\"edits\":[{\"find\":" + Json(first) + ",\"replace\":" + Json(first + " (edited)") + "}]}";
            }
            if (schema.Contains("\"ops\"", StringComparison.Ordinal)) return "{\"ops\":[{\"op\":\"set\",\"key\":\"status\",\"value\":[\"done\"]}]}";
            if (schema.Contains("\"title\"", StringComparison.Ordinal)) return "{\"title\":\"AI test note\",\"body\":\"- First point\"}";
            return "{\"text\":\"Test text from the model.\"}";
        }

        private static string Json(string value) => System.Text.Json.JsonEncodedText.Encode(value.TrimEnd('\r')).ToString() is var encoded ? "\"" + encoded + "\"" : string.Empty;
    }

    private static unsafe bool HasPackageIdentity()
    {
        uint length = 0;
        // APPMODEL_ERROR_NO_PACKAGE (15700): the process has no package identity.
        return GetCurrentPackageFullName(ref length, null) != 15700;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern unsafe int GetCurrentPackageFullName(ref uint length, char* name);
}
