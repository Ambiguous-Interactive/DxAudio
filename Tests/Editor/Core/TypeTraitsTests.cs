namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;

    public sealed class TypeTraitsTests
    {
        [Test]
        public void OnlyAClassAnInterfaceOrANullableStructCanBeNull()
        {
            Assert.That(TypeTraits<string>.CanBeNull, Is.True, "a class");
            Assert.That(TypeTraits<IDisposable>.CanBeNull, Is.True, "an interface");
            Assert.That(TypeTraits<int?>.CanBeNull, Is.True, "a nullable struct");
            Assert.That(TypeTraits<int>.CanBeNull, Is.False, "a struct");
            Assert.That(TypeTraits<DayOfWeek>.CanBeNull, Is.False, "an enum");
        }
    }
}
