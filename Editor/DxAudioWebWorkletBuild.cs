namespace WallstopStudios.DxAudio.Editor
{
    using System.IO;
    using System.IO.Compression;
    using UnityEditor;
    using UnityEditor.Build;
    using UnityEditor.Compilation;

    /// <summary>
    /// Adds the files with which a WebGL player renders a <see cref="DspLiveVoice"/> on the browser's audio thread. They go to
    /// <c>StreamingAssets/DxAudio</c> of the build and never into the project. A player without them renders on the main thread.
    /// </summary>
    internal sealed class DxAudioWebWorkletBuild : BuildPlayerProcessor
    {
        private const string WebAssemblyName = "WallstopStudios.DxAudio.WebGL";
        private const string ModuleName = "dxaudio-worklet.wasm.bytes";
        private const string PackedModuleName = "dxaudio-worklet.wasm.gz";
        private const string ScriptName = "dxaudio-worklet.js";
        private const string LicensesName = "LICENSES.txt";
        private const string OutputFolder = "Library/DxAudioWorklet";

        /// <summary>Writes the files of <paramref name="source"/> to <paramref name="folder"/>, with the module packed, and returns its full path.</summary>
        internal static string WriteFiles(string source, string folder)
        {
            string output = Path.GetFullPath(folder);
            _ = Directory.CreateDirectory(output);
            CopyBytes(source, output, ScriptName);

            // The module holds code of the .NET runtime, whose license asks for its notice in each copy.
            CopyBytes(source, output, LicensesName);

            // Few servers pack a .wasm file from this folder, and it is three times as large.
            using FileStream module = File.OpenRead(Path.Combine(source, ModuleName));
            using FileStream packed = File.Create(Path.Combine(output, PackedModuleName));
            using GZipStream gzip = new(packed, CompressionLevel.Optimal);
            module.CopyTo(gzip);
            return output;
        }

        // The package can be in Packages or in Assets.
        internal static string FindSourceFolder()
        {
            string definition = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(WebAssemblyName);
            string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(definition)) ?? string.Empty, "Worklet");
            if (!File.Exists(Path.Combine(folder, ModuleName)))
            {
                throw new BuildFailedException($"DxAudio needs \"{folder}\" for a WebGL build, and it has no \"{ModuleName}\". Install the package again.");
            }

            return folder;
        }

        // File.Copy also copies a read-only mark, such as Perforce sets, and then the next build cannot write over the file.
        private static void CopyBytes(string source, string output, string name)
        {
            File.WriteAllBytes(Path.Combine(output, name), File.ReadAllBytes(Path.Combine(source, name)));
        }

        /// <inheritdoc />
        public override void PrepareForBuild(BuildPlayerContext buildPlayerContext)
        {
            if (buildPlayerContext.BuildPlayerOptions.target == BuildTarget.WebGL)
            {
                buildPlayerContext.AddAdditionalPathToStreamingAssets(WriteFiles(FindSourceFolder(), OutputFolder), "DxAudio");
            }
        }
    }
}
