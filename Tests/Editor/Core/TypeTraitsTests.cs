namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using NUnit.Framework;

    public sealed class TypeTraitsTests
    {
        [Test]
        public void OnlyAClassOrAnInterfaceIsAReferenceType()
        {
            Assert.That(TypeTraits<string>.IsReferenceType, Is.True, "a class");
            Assert.That(TypeTraits<IDisposable>.IsReferenceType, Is.True, "an interface");
            Assert.That(TypeTraits<int?>.IsReferenceType, Is.False, "a nullable struct");
            Assert.That(TypeTraits<int>.IsReferenceType, Is.False, "a struct");
            Assert.That(TypeTraits<DayOfWeek>.IsReferenceType, Is.False, "an enum");
        }

        [Test]
        public void OnlyAReferenceTypeOrANullableStructCanBeNull()
        {
            Assert.That(TypeTraits<string>.CanBeNull, Is.True, "a class");
            Assert.That(TypeTraits<IDisposable>.CanBeNull, Is.True, "an interface");
            Assert.That(TypeTraits<int?>.CanBeNull, Is.True, "a nullable struct");
            Assert.That(TypeTraits<int>.CanBeNull, Is.False, "a struct");
            Assert.That(TypeTraits<DayOfWeek>.CanBeNull, Is.False, "an enum");
        }
    }
}
