namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System.IO;
    using System.IO.Compression;
    using NUnit.Framework;
    using WallstopStudios.DxAudio.Editor;

    [TestFixture]
    public sealed class DxAudioWebWorkletBuildTests
    {
        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }

        [Test]
        public void ABuildGetsTheScriptTheModuleAndItsNotices()
        {
            string output = DxAudioWebWorkletBuild.WriteFiles(DxAudioWebWorkletBuild.FindSourceFolder(), _folder);

            Assert.That(output, Is.EqualTo(Path.GetFullPath(_folder)));
            string[] files = Directory.GetFiles(output);
            int fileCount = files.Length;
            for (int i = 0; i < fileCount; ++i)
            {
                files[i] = Path.GetFileName(files[i]);
            }

            Assert.That(files, Is.EquivalentTo(new[] { "LICENSES.txt", "dxaudio-worklet.js", "dxaudio-worklet.wasm.gz" }));
            Assert.That(File.ReadAllText(Path.Combine(output, "dxaudio-worklet.js")), Does.Contain("registerProcessor"));
            Assert.That(File.ReadAllText(Path.Combine(output, "LICENSES.txt")), Does.Contain("The MIT License"));

            byte[] header = new byte[4];
            using FileStream packed = File.OpenRead(Path.Combine(output, "dxaudio-worklet.wasm.gz"));
            using GZipStream module = new(packed, CompressionMode.Decompress);
            Assert.That(module.Read(header, 0, header.Length), Is.EqualTo(header.Length));
            Assert.That(header, Is.EqualTo(new byte[] { 0, (byte)'a', (byte)'s', (byte)'m' }));
        }

        [Test]
        public void ASecondBuildWritesOverTheFilesOfAReadOnlyPackage()
        {
            string source = Path.Combine(_folder, "source");
            string output = Path.Combine(_folder, "output");
            _ = Directory.CreateDirectory(source);
            string[] names = { "LICENSES.txt", "dxaudio-worklet.js", "dxaudio-worklet.wasm.bytes" };
            try
            {
                foreach (string name in names)
                {
                    string file = Path.Combine(source, name);
                    File.WriteAllText(file, name);
                    File.SetAttributes(file, FileAttributes.ReadOnly);
                }

                _ = DxAudioWebWorkletBuild.WriteFiles(source, output);
                _ = DxAudioWebWorkletBuild.WriteFiles(source, output);
                Assert.That(File.ReadAllText(Path.Combine(output, "dxaudio-worklet.js")), Is.EqualTo("dxaudio-worklet.js"));
            }
            finally
            {
                foreach (string name in names)
                {
                    File.SetAttributes(Path.Combine(source, name), FileAttributes.Normal);
                }
            }
        }
    }
}
