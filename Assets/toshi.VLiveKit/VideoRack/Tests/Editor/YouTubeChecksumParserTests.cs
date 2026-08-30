using System.IO;
using NUnit.Framework;

namespace VLiveKit.VideoRack.Editor.Tests
{
    public sealed class YouTubeChecksumParserTests
    {
        private const string AssetName = "deno-x86_64-pc-windows-msvc.zip";
        private const string UpperHash =
            "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        private const string LowerHash =
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string InvalidChecksumMessage = "The Deno checksum file was not recognized.";

        [Test]
        public void ParsesRawHashAndNormalizesCase()
        {
            var actual = Parse("\uFEFF" + UpperHash + "\r\n");

            Assert.That(actual, Is.EqualTo(LowerHash));
        }

        [TestCase("  ")]
        [TestCase(" *")]
        public void ParsesGnuChecksum(string separator)
        {
            var actual = Parse(UpperHash + separator + AssetName);

            Assert.That(actual, Is.EqualTo(LowerHash));
        }

        [Test]
        public void ParsesCurrentWindowsPowerShellChecksum()
        {
            var text =
                "Algorithm : SHA256\r\n" +
                "Hash      : " + UpperHash + "\r\n" +
                @"Path      : C:\a\deno\deno\target\release\" + AssetName;

            var actual = Parse(text);

            Assert.That(actual, Is.EqualTo(LowerHash));
        }

        [Test]
        public void ParsesReorderedPowerShellFieldsAndPortablePath()
        {
            var text =
                "path : \"/opt/deno/" + AssetName + "\"\n" +
                "hash : " + UpperHash + "\n" +
                "algorithm : sha256";

            var actual = Parse(text);

            Assert.That(actual, Is.EqualTo(LowerHash));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" \r\n\t ")]
        public void RejectsMissingChecksum(string text)
        {
            AssertInvalid(text);
        }

        [TestCase("SHA1")]
        [TestCase("SHA512")]
        [TestCase("SHA-256")]
        public void RejectsWrongPowerShellAlgorithm(string algorithm)
        {
            AssertInvalid(PowerShellChecksum(algorithm, UpperHash, AssetName));
        }

        [Test]
        public void RejectsMissingPowerShellField()
        {
            AssertInvalid(
                "Algorithm : SHA256\n" +
                "Hash : " + UpperHash);

            AssertInvalid(
                "Algorithm : SHA256\n" +
                "Path : " + AssetName);

            AssertInvalid(
                "Hash : " + UpperHash + "\n" +
                "Path : " + AssetName);
        }

        [Test]
        public void RejectsWrongLengthPowerShellHash()
        {
            AssertInvalid(PowerShellChecksum("SHA256", LowerHash.Substring(0, 63), AssetName));
            AssertInvalid(PowerShellChecksum("SHA256", LowerHash + "0", AssetName));
        }

        [Test]
        public void RejectsNonHexPowerShellHash()
        {
            var nonHexHash = LowerHash.Substring(0, 63) + "z";

            AssertInvalid(PowerShellChecksum("SHA256", nonHexHash, AssetName));
        }

        [TestCase("other.zip")]
        [TestCase("deno-x86_64-pc-windows-msvc.zip.sig")]
        [TestCase(@"C:\downloads\deno-x86_64-pc-windows-msvc.zip.sig")]
        public void RejectsWrongPowerShellPath(string path)
        {
            AssertInvalid(PowerShellChecksum("SHA256", UpperHash, path));
        }

        [Test]
        public void RejectsDuplicatePowerShellField()
        {
            AssertInvalid(
                PowerShellChecksum("SHA256", UpperHash, AssetName) + "\n" +
                "Hash : " + LowerHash);

            AssertInvalid(
                PowerShellChecksum("SHA256", UpperHash, AssetName) + "\n" +
                "Algorithm : SHA256");
        }

        [Test]
        public void RejectsUnknownPowerShellField()
        {
            AssertInvalid(
                PowerShellChecksum("SHA256", UpperHash, AssetName) + "\n" +
                "Length : 1234");
        }

        [Test]
        public void RejectsMultipleLegacyRecords()
        {
            AssertInvalid(
                UpperHash + "  " + AssetName + "\n" +
                LowerHash + "  " + AssetName);
        }

        [Test]
        public void RejectsLegacyHashWithoutTokenBoundary()
        {
            AssertInvalid(LowerHash + "0  " + AssetName);
        }

        [Test]
        public void RejectsLegacyFilenameSuffix()
        {
            AssertInvalid(UpperHash + "  " + AssetName + ".sig");
        }

        [Test]
        public void RejectsMixedLegacyAndPowerShellFormats()
        {
            AssertInvalid(
                UpperHash + "  " + AssetName + "\n" +
                PowerShellChecksum("SHA256", UpperHash, AssetName));
        }

        [Test]
        public void RejectsUnmatchedPathQuote()
        {
            AssertInvalid(PowerShellChecksum("SHA256", UpperHash, "\"" + AssetName));
        }

        private static string Parse(string text)
        {
            return YouTubeChecksumParser.ParseSingleChecksum(text, AssetName);
        }

        private static string PowerShellChecksum(string algorithm, string hash, string path)
        {
            return
                "Algorithm : " + algorithm + "\n" +
                "Hash : " + hash + "\n" +
                "Path : " + path;
        }

        private static void AssertInvalid(string text)
        {
            var exception = Assert.Throws<InvalidDataException>(() => Parse(text));
            Assert.That(exception.Message, Is.EqualTo(InvalidChecksumMessage));
        }
    }
}
