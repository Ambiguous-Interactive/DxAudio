namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Reflection;
    using NUnit.Framework;
    using UnityEditor;
    using UnityEngine;

    public sealed class ComponentIconTests
    {
        private const string IconRoot = "Packages/com.wallstop-studios.dxaudio/Editor/Icons/";

        [TestCase(typeof(SfxPlayer))]
        [TestCase(typeof(MusicPlayer))]
        [TestCase(typeof(DspLiveVoice))]
        [TestCase(typeof(AudioDiagnosticsOverlay))]
        [TestCase(typeof(AudioFilterHost))]
        [TestCase(typeof(AudioMixBus))]
        public void PlayerUsesThePackageMark(Type player)
        {
            foreach (CustomAttributeData attribute in player.GetCustomAttributesData())
            {
                if (attribute.AttributeType == typeof(IconAttribute))
                {
                    Assert.That(attribute.ConstructorArguments[0].Value, Is.EqualTo(IconRoot + "DxAudio.png"));
                    return;
                }
            }

            Assert.Fail($"{player.Name} needs a package icon.");
        }

        [TestCase("DxAudio.png", 16)]
        [TestCase("d_DxAudio.png", 16)]
        [TestCase("DxAudio@2x.png", 32)]
        [TestCase("d_DxAudio@2x.png", 32)]
        public void BothEditorSkinsUseAnUncompressedMarkAtNativeSize(string file, int size)
        {
            string path = IconRoot + file;
            Texture2D mark = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            Assert.That(mark != null, Is.True, path);
            Assert.That(mark.width, Is.EqualTo(size));
            Assert.That(mark.height, Is.EqualTo(size));
            Assert.That(mark.mipmapCount, Is.EqualTo(1));

            TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
            Assert.That(importer != null, Is.True, path);
            Assert.That(importer.textureCompression, Is.EqualTo(TextureImporterCompression.Uncompressed));
        }
    }
}
