using LibDescent.Data;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;

namespace LibDescent.Tests
{
    [TestFixture(typeof(PIGFile))]
    [TestFixture(typeof(POGFile))]
    public class ImageArchiveReloadTests<T> where T : IDataFile, IImageProvider, new()
    {
        //PIGFile keeps a placeholder at index 0 that is never saved, POGFile has no such thing.
        private static readonly string[] Placeholder = typeof(T) == typeof(PIGFile) ? new[] { "bogus" } : Array.Empty<string>();

        private static PIGImage MakeImage(string name, byte color, bool compressed = false, ushort replacementNum = 0)
        {
            PIGImage image = new(8, 8, 0, 0, 0, 0, name, 0);
            image.Data = Pixels(color);
            image.RLECompressed = compressed;
            image.ReplacementNum = replacementNum;
            return image;
        }

        private static byte[] Pixels(byte color) => Enumerable.Repeat(color, 8 * 8).ToArray();

        private static T MakeFile(params PIGImage[] images)
        {
            T file = new();
            file.Bitmaps.AddRange(images);
            return file;
        }

        private static byte[] Save(T file)
        {
            using MemoryStream ms = new();
            file.Write(ms);
            return ms.ToArray();
        }

        private static string[] Names(T file) => file.Bitmaps.Select(b => b.Name).ToArray();

        [Test]
        public void ReadReplacesBitmapsFromPreviousRead()
        {
            T file = new();
            file.Read(new MemoryStream(Save(MakeFile(MakeImage("old1", 1), MakeImage("old2", 2), MakeImage("old3", 3)))));

            byte[] saved = Save(MakeFile(MakeImage("new1", 4, true, 5), MakeImage("new2", 6, false, 7)));
            file.Read(new MemoryStream(saved));

            Assert.That(Names(file), Is.EqualTo(Placeholder.Concat(new[] { "new1", "new2" }).ToArray()));
            PIGImage[] images = file.Bitmaps.Skip(Placeholder.Length).ToArray();
            Assert.That(images[0].GetData(), Is.EqualTo(Pixels(4)));
            Assert.That(images[1].GetData(), Is.EqualTo(Pixels(6)));
            if (typeof(T) == typeof(POGFile)) //PIG files don't store these
                Assert.That(images.Select(b => (int)b.ReplacementNum).ToArray(), Is.EqualTo(new[] { 5, 7 }));

            Assert.That(Save(file), Is.EqualTo(saved));
        }

        [Test]
        public void ReadReplacesBitmapsChangedByCaller([Values] bool addOwnImage)
        {
            T file = new();
            file.Bitmaps.Clear();
            if (addOwnImage)
                file.Bitmaps.Add(MakeImage("own", 1));

            byte[] saved = Save(MakeFile(MakeImage("new1", 2), MakeImage("new2", 3)));
            file.Read(new MemoryStream(saved));

            Assert.That(Names(file), Is.EqualTo(Placeholder.Concat(new[] { "new1", "new2" }).ToArray()));
            Assert.That(Save(file), Is.EqualTo(saved));
        }

        [Test]
        public void FailedReadKeepsOldBitmaps()
        {
            T file = MakeFile(MakeImage("old1", 1), MakeImage("old2", 2));
            string[] names = Names(file);
            byte[] before = Save(file);

            PIGImage[] images = { MakeImage("new1", 3), MakeImage("new2", 4, true) };
            byte[] saved = Save(MakeFile(images));

            byte[] badHeader = (byte[])saved.Clone();
            badHeader[0] ^= 0xFF;
            Assert.That(() => file.Read(new MemoryStream(badHeader)), Throws.InstanceOf<InvalidDataException>());
            Assert.That(Names(file), Is.EqualTo(names));

            //Cut the file off at every point up to the end of the last image's length field, which includes all of the first image's pixel data.
            //Read doesn't notice if the data after that is cut short.
            int lastLengthEnd = saved.Length - images[1].GetSize() + 4;
            for (int length = 0; length < lastLengthEnd; length++)
            {
                Assert.That(() => file.Read(new MemoryStream(saved, 0, length)), Throws.InstanceOf<EndOfStreamException>(), $"Cut at {length}");
                Assert.That(Names(file), Is.EqualTo(names), $"Cut at {length}");
            }
            Assert.That(Save(file), Is.EqualTo(before));
        }
    }
}
