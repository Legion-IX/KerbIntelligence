using System;

namespace Kerbintelligence.Core.Context
{
    /// <summary>
    /// Reads the player's agency identity from Space Center Identity (LegionIX.SpaceCenterIdentity.Agency) when that
    /// mod is installed. Bound by member name, so neither mod needs the other.
    /// </summary>
    public sealed class AgencyIdentityLink
    {
        public const string TypeName = "LegionIX.SpaceCenterIdentity.Agency";
        public const string ChangedEventName = "onAgencyIdentityChanged";

        private readonly Func<bool> _isConfigured;
        private readonly Func<string> _id, _name, _fullName;

        private AgencyIdentityLink(Func<bool> isConfigured, Func<string> id, Func<string> name, Func<string> fullName)
        {
            _isConfigured = isConfigured;
            _id = id;
            _name = name;
            _fullName = fullName;
        }

        /// <summary>Null when the type is missing or does not have the expected members.</summary>
        public static AgencyIdentityLink Connect(Type agency)
        {
            if (agency == null) return null;
            var configured = Getter<Func<bool>>(agency, "IsConfigured", typeof(bool));
            var id = Getter<Func<string>>(agency, "Id", typeof(string));
            var name = Getter<Func<string>>(agency, "Name", typeof(string));
            var full = Getter<Func<string>>(agency, "FullName", typeof(string));
            return configured == null || id == null || name == null || full == null ? null : new AgencyIdentityLink(configured, id, name, full);
        }

        private static T Getter<T>(Type type, string property, Type valueType) where T : class
        {
            var p = type.GetProperty(property);
            var get = p != null && p.PropertyType == valueType ? p.GetGetMethod() : null;
            return get != null && get.IsStatic ? Delegate.CreateDelegate(typeof(T), get) as T : null;
        }

        /// <summary>Fills the identity in. An agency the player hasn't named stays blank.</summary>
        public void Read(GameStateSnapshot s)
        {
            s.AgencyId = _id() ?? "";
            if (!_isConfigured()) return;
            s.AgencyName = (_name() ?? "").Trim();
            s.AgencyFullName = (_fullName() ?? "").Trim();
        }
    }
}
