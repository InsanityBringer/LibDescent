using LibDescent.Data;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Text;

namespace LibDescent.Tests
{
    public class Descent1PIGFileTests
    {
        [Test]
        public void LoadD15PigFile()
        {
            Descent1PIGFile piggie = new();
            using FileStream file = File.OpenRead(TestUtils.RequireD1Pig());
            piggie.Read(file);
        }

        [Test]
        public void SaveD15PigFile()
        {
            Descent1PIGFile piggie = new();

            string path = TestUtils.RequireD1Pig();
            using (FileStream file = File.OpenRead(path))
            {
                piggie.Read(file);
            }

            byte[] newFileBytes = null;
            using (MemoryStream ms = new())
            {
                piggie.Write(ms);

                // Now compare the bytes
                ms.Position = 0;
                newFileBytes = ms.ToArray();
            }

            byte[] realBytes = File.ReadAllBytes(path);
            Assert.AreEqual(realBytes.Length, newFileBytes.Length);
            Assert.AreEqual(realBytes, newFileBytes);
        }

        [Test]
        [Explicit("This just swaps a model")]
        public void SwapModelsTest()
        {
            Descent1PIGFile piggie = new();

            string path = TestUtils.RequireD1Pig();
            string outputPath = TestUtils.RequireD1OutputPig();

            using (FileStream file = File.OpenRead(path))
            {
                piggie.Read(file);
            }

            piggie.Models[5] = piggie.Models[2];

            using (FileStream newFile = File.OpenWrite(outputPath))
            {
                piggie.Write(newFile);
            }
        }

        /// <summary>
        /// Builds a PIG file without game data, with 8x8 bitmaps and 4 byte sounds that are filled with their own index plus one.
        /// </summary>
        private static byte[] MakePigWithoutGameData(string[] bitmaps, string[] sounds)
        {
            using MemoryStream ms = new();
            using BinaryWriter bw = new(ms);
            bw.Write(bitmaps.Length);
            bw.Write(sounds.Length);
            for (int i = 0; i < bitmaps.Length; i++)
            {
                bw.Write(Encoding.ASCII.GetBytes(bitmaps[i].PadRight(8, '\0')));
                bw.Write(new byte[] { 0, 8, 8, 0, 0 }); //Frame data, width, height, flags, average color
                bw.Write(i * 64);
            }
            for (int i = 0; i < sounds.Length; i++)
            {
                bw.Write(Encoding.ASCII.GetBytes(sounds[i].PadRight(8, '\0')));
                bw.Write(4);
                bw.Write(4);
                bw.Write(bitmaps.Length * 64 + i * 4);
            }
            for (int i = 0; i < bitmaps.Length; i++)
                bw.Write(Enumerable.Repeat((byte)(i + 1), 64).ToArray());
            for (int i = 0; i < sounds.Length; i++)
                bw.Write(Enumerable.Repeat((byte)(i + 1), 4).ToArray());
            return ms.ToArray();
        }

        [Test]
        public void ReadReplacesBitmapsAndSoundsFromPreviousRead()
        {
            Descent1PIGFile piggie = new(loadData: false);
            piggie.Read(new MemoryStream(MakePigWithoutGameData(new[] { "old1", "old2", "old3" }, new[] { "olds1", "olds2" })));
            piggie.Read(new MemoryStream(MakePigWithoutGameData(new[] { "new1", "new2" }, new[] { "news1" })));

            Assert.That(piggie.Bitmaps.Select(b => b.Name).ToArray(), Is.EqualTo(new[] { "bogus", "new1", "new2" }));
            Assert.That(piggie.Bitmaps[2].GetData(), Is.EqualTo(Enumerable.Repeat((byte)2, 64).ToArray()));
            Assert.That(piggie.Sounds.Select(s => s.Name).ToArray(), Is.EqualTo(new[] { "news1" }));
            Assert.That(piggie.Sounds[0].Data, Is.EqualTo(new byte[] { 1, 1, 1, 1 }));
        }

        [Test]
        public void FailedReadKeepsOldBitmapsAndSounds()
        {
            Descent1PIGFile piggie = new(loadData: false);
            piggie.Read(new MemoryStream(MakePigWithoutGameData(new[] { "old1", "old2" }, new[] { "olds1" })));

            byte[] saved = MakePigWithoutGameData(new[] { "new1" }, new[] { "news1" });
            //Mark the bitmap as compressed, so that its pixel data starts with a length field
            const int flagsOffset = 8 + 8 + 3; //Bitmap and sound count, name, then frame data, width and height
            int directoryEnd = saved.Length - 64 - 4;
            saved[flagsOffset] = PIGImage.BM_FLAG_RLE;
            BitConverter.GetBytes(64).CopyTo(saved, directoryEnd);

            //Cut the file off at every point up to the end of the length field. Read doesn't notice if the data after that is cut short.
            for (int length = 0; length < directoryEnd + 4; length++)
            {
                Assert.That(() => piggie.Read(new MemoryStream(saved, 0, length)), Throws.Exception, $"Cut at {length}");
                Assert.That(piggie.Bitmaps.Select(b => b.Name).ToArray(), Is.EqualTo(new[] { "bogus", "old1", "old2" }), $"Cut at {length}");
                Assert.That(piggie.Sounds.Select(s => s.Name).ToArray(), Is.EqualTo(new[] { "olds1" }), $"Cut at {length}");
            }

            //The whole file is fine
            piggie.Read(new MemoryStream(saved));
            Assert.That(piggie.Bitmaps.Select(b => b.Name).ToArray(), Is.EqualTo(new[] { "bogus", "new1" }));
        }

        /// <summary>
        /// Similar to <see cref="BSPTreeTests.GenerateBSPTest"/> except it writes the updated model to a PIG file
        /// then verifies the write was correct.
        /// </summary>
        [Test]
        public void RebuildModelRoundTrip()
        {
            string pigPath = TestUtils.RequireD1Pig();
            Descent1PIGFile pig = new();
            using (FileStream stream = new(pigPath, FileMode.Open, FileAccess.Read))
            {
                pig.Read(stream);
            }
            // Separate unmodified copy to compare models against
            Descent1PIGFile original = new();
            using (FileStream stream = new(pigPath, FileMode.Open, FileAccess.Read))
            {
                original.Read(stream);
            }
            int originalModelCount = original.numModels;

            // Rebuild a model from a POF file
            Polymodel model = POFReader.ReadPOFFile(TestUtils.GetResourceStream("NewConcussion.pof"));
            model.ExpandSubmodels();
            PolymodelBuilder polymodelBuilder = new();
            polymodelBuilder.RebuildModel(model);

            // Replace, write pig, reload pig
            const int replacedIndex = 5;
            pig.Models[replacedIndex] = model;
            Descent1PIGFile reloaded = new();
            using (MemoryStream ms = new())
            {
                pig.Write(ms);
                ms.Seek(0, SeekOrigin.Begin);
                reloaded.Read(ms);
            }

            Assert.AreEqual(originalModelCount, reloaded.numModels);
            // Make sure the replaced model was written correctly
            AssertPigModelsEqual(model, reloaded.Models[replacedIndex], $"Replaced model {replacedIndex}");

            // Make sure neighboring models were not corrupted
            foreach (int i in new[] { replacedIndex - 1, replacedIndex + 1 })
            {
                AssertPigModelsEqual(original.Models[i], reloaded.Models[i], $"Neighboring model {i}");
            }
        }

        /// <summary>
        /// Helper function that compares two polymodels and checks that they are equal.
        /// (Some submodel fields are skipped for brevity.)
        /// </summary>
        private static void AssertPigModelsEqual(Polymodel expected, Polymodel actual, string label)
        {
            void AssertFixVectorsEqual(FixVector expected, FixVector actual, string label)
            {
                Assert.AreEqual(expected.X.value, actual.X.value, $"{label}.X");
                Assert.AreEqual(expected.Y.value, actual.Y.value, $"{label}.Y");
                Assert.AreEqual(expected.Z.value, actual.Z.value, $"{label}.Z");
            }

            Assert.AreEqual(expected.NumSubmodels, actual.NumSubmodels, $"{label}: NumSubmodels");
            Assert.AreEqual(expected.ModelIDTASize, actual.ModelIDTASize, $"{label}: ModelIDTASize");
            Assert.AreEqual(expected.ModelIDTAPointer, actual.ModelIDTAPointer, $"{label}: ModelIDTAPointer");
            for (int s = 0; s < Polymodel.MaxSubmodels; s++)
            {
                Submodel e = expected.Submodels[s];
                Submodel a = actual.Submodels[s];
                string sub = $"{label}: Submodels[{s}]";
                Assert.AreEqual(e.Pointer, a.Pointer, $"{sub}.Pointer");
                AssertFixVectorsEqual(e.Offset, a.Offset, $"{sub}.Offset");
                AssertFixVectorsEqual(e.Normal, a.Normal, $"{sub}.Normal");
                AssertFixVectorsEqual(e.Point, a.Point, $"{sub}.Point");
                Assert.AreEqual(e.Radius.value, a.Radius.value, $"{sub}.Radius");
                Assert.AreEqual(e.Parent, a.Parent, $"{sub}.Parent");
                AssertFixVectorsEqual(e.Mins, a.Mins, $"{sub}.Mins");
                AssertFixVectorsEqual(e.Maxs, a.Maxs, $"{sub}.Maxs");
            }
            AssertFixVectorsEqual(expected.Mins, actual.Mins, $"{label}: Mins");
            AssertFixVectorsEqual(expected.Maxs, actual.Maxs, $"{label}: Maxs");
            Assert.AreEqual(expected.Radius.value, actual.Radius.value, $"{label}: Radius");
            Assert.AreEqual(expected.NumTextures, actual.NumTextures, $"{label}: NumTextures");
            Assert.AreEqual(expected.FirstTexture, actual.FirstTexture, $"{label}: FirstTexture");
            Assert.AreEqual(expected.SimplerModels, actual.SimplerModels, $"{label}: SimplerModels");
            Assert.AreEqual(expected.InterpreterData, actual.InterpreterData, $"{label}: InterpreterData");
            Assert.AreEqual(expected.DyingModelnum, actual.DyingModelnum, $"{label}: DyingModelnum");
            Assert.AreEqual(expected.DeadModelnum, actual.DeadModelnum, $"{label}: DeadModelnum");
        }
    }
}
