namespace WallstopStudios.DxAudio.Controls
{
    using System;

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    /// <summary>A reachable type whose docs cite what users can and cannot reach.</summary>
    /// <remarks>
    /// <see cref="Hidden"/> is an internal type. // flagged: doc-cref
    /// <see cref="Hidden.Shown"/> is a public member of an internal type. // flagged: doc-cref
    /// <seealso cref="Secret"/> is a private constant. // flagged: doc-cref
    /// <see cref="Derived"/> is a private protected method. // flagged: doc-cref
    /// <see cref="Inner"/> is a protected type, <see cref="Shared"/> a protected internal field and <see cref="Kind.Picked"/> a public value.
    /// <see cref="Pick"/> names overloads, one public, and <see cref="Math.Min(int, int)"/> a reference.
    /// <see cref="Hide"/> names overloads, none public. // flagged: doc-cref
    /// <see cref="NotDeclaredAnywhere"/> does not resolve.
    /// </remarks>
    public class PublicDocCrefsControl
    {
        private const int Secret = 1;

        /// <summary>Two public fields that cite <see cref="Secret"/>.</summary> // flagged: doc-cref
        public static int First,
            Second;

        /// <summary>A protected internal field that cites <see cref="Kind"/>.</summary>
        protected internal static int Shared;

        /// <summary>Picks a number.</summary>
        /// <exception cref="Hidden">Never.</exception> // flagged: doc-cref
        [Obsolete("The attribute leads the member, so the docs still belong to it.")]
        public static int Pick(int value)
        {
            /// <summary>A local function's comment belongs to no member: <see cref="Hidden"/>.</summary>
            static int Local(int number)
            {
                return number;
            }

            return Local(value);
        }

        /// <summary>A protected member that cites <see cref="Inner"/> and <see cref="Derived"/>.</summary> // flagged: doc-cref
        protected static int Protected()
        {
            return Derived();
        }

        /// <summary>A private member that cites <see cref="Hidden"/> freely.</summary>
        private protected static int Derived()
        {
            return Hide(Secret) + Hide(nameof(Derived));
        }

        /// <summary>The internal overload of <see cref="Pick(int)"/>; its docs cite <see cref="Hidden"/> freely.</summary>
        internal static int Pick(string value)
        {
            return value.Length;
        }

        /// <summary>One of two private overloads.</summary>
        private static int Hide(int value)
        {
            return value;
        }

        /// <summary>The other private overload.</summary>
        private static int Hide(string value)
        {
            return value.Length;
        }

        /// <summary>What a pick can be.</summary>
        public enum Kind
        {
            [Obsolete("Use a specific Kind value instead of Unknown.", true)]
            Unknown = 0,

            /// <summary>Picked as <see cref="Hidden"/> picks.</summary> // flagged: doc-cref
            Picked = 1,
        }

        /// <summary>A public interface member, public without a modifier.</summary>
        public interface IShown
        {
            /// <summary>Shows <see cref="Secret"/>.</summary> // flagged: doc-cref
            int Show();
        }

        /// <summary>A protected type.</summary>
        protected sealed class Inner { }

        /// <summary>An internal type: its docs and its public members' docs cite <see cref="Secret"/> freely.</summary>
        internal sealed class Hidden
        {
            /// <summary>Shows <see cref="Secret"/>.</summary>
            public int Shown => Secret;

            /// <summary>A public type in an internal one, so users cannot reach it: <see cref="Derived"/>.</summary>
            public sealed class Nested { }
        }
    }
}
