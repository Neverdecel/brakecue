using System;
using System.Collections.Generic;
using System.Reflection;

namespace BrakeCuePlugin
{
    /// <summary>
    /// Reads a sim's raw telemetry object (<c>StatusDataBase.GetRawDataObject()</c>) by dotted field
    /// path, e.g. <c>Player.LocalAcceleration.Z</c>. Going through reflection keeps the plugin free
    /// of the sim reader assemblies' types; lookups are cached per type, so a tick costs a few
    /// field reads.
    /// </summary>
    internal static class RawFields
    {
        private static readonly Dictionary<string, MemberInfo[]> Paths = new Dictionary<string, MemberInfo[]>();

        public static double? GetDouble(object raw, string path)
        {
            object v = Get(raw, path);
            if (v == null) return null;
            try
            {
                double d = Convert.ToDouble(v);
                return double.IsNaN(d) || double.IsInfinity(d) ? (double?)null : d;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static object Get(object raw, string path)
        {
            if (raw == null) return null;
            var members = Resolve(raw.GetType(), path);
            if (members == null) return null;
            object v = raw;
            foreach (var m in members)
            {
                v = m is FieldInfo f ? f.GetValue(v) : ((PropertyInfo)m).GetValue(v);
                if (v == null) return null;
            }
            return v;
        }

        private static MemberInfo[] Resolve(Type type, string path)
        {
            string key = type.FullName + ":" + path;
            lock (Paths)
            {
                if (Paths.TryGetValue(key, out var cached)) return cached;
                var parts = path.Split('.');
                var members = new MemberInfo[parts.Length];
                Type t = type;
                for (int i = 0; i < parts.Length && members != null; i++)
                {
                    MemberInfo m = (MemberInfo)t.GetField(parts[i]) ?? t.GetProperty(parts[i]);
                    if (m == null) members = null;
                    else
                    {
                        members[i] = m;
                        t = m is FieldInfo f ? f.FieldType : ((PropertyInfo)m).PropertyType;
                    }
                }
                Paths[key] = members; // null when the field does not exist, so it is not looked up again
                return members;
            }
        }
    }
}
