// OpenBVE VR: a heap snapshot by type, for the Quest budget run (docs/standalone-study.md §7, stage S0b): what the live
// managed data is made of, so a baked pack for a standalone headset knows what to leave out. No profiler needed.
//
// It walks every object reachable from the static fields of the game's own assemblies (not the .NET ones) and adds up
// an estimate of each object's size (header + fields, arrays by length) by type. Objects whose fields hold no references
// (vertices, colours) are counted per reference, without the identity check, to keep the walk fast: shared ones are
// counted more than once, so their line is an upper bound. Objects only reachable from a thread's stack are missed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace OpenBve.Graphics
{
	internal static class VrHeapReport
	{
		private sealed class RefEq : IEqualityComparer<object>
		{
			public new bool Equals(object a, object b) => ReferenceEquals(a, b);
			public int GetHashCode(object o) => RuntimeHelpers.GetHashCode(o);
		}

		private sealed class TypeInfo
		{
			internal FieldInfo[] RefFields;   // fields that can hold references (classes, or structs holding them)
			internal long Size;               // instance size (classes) or inline size (structs)
			internal bool Leaf;               // no references at all
			internal bool Skip;
		}

		private static readonly Dictionary<Type, TypeInfo> infos = new Dictionary<Type, TypeInfo>();

		/// <summary>Walks the heap and writes the top types to the log. Returns the lines.</summary>
		internal static List<string> Run(Action<string> log, double maxSeconds = 150)
		{
			Stopwatch sw = Stopwatch.StartNew();
			Dictionary<Type, long[]> byType = new Dictionary<Type, long[]>(); // bytes, count
			HashSet<object> seen = new HashSet<object>(new RefEq());
			Stack<KeyValuePair<object, string>> todo = new Stack<KeyValuePair<object, string>>();
			Dictionary<string, long> byRoot = new Dictionary<string, long>();
			Dictionary<string, long> byOwner = new Dictionary<string, long>();
			long total = 0;
			bool cut = false;

			void Add(Type t, long bytes)
			{
				if (!byType.TryGetValue(t, out long[] a)) byType.Add(t, a = new long[2]);
				a[0] += bytes; a[1]++;
				total += bytes;
			}

			foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
			{
				string an = asm.GetName().Name;
				if (asm.IsDynamic || an.StartsWith("System") || an == "mscorlib" || an.StartsWith("Microsoft")) continue;
				Type[] types;
				try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray(); }
				foreach (Type t in types)
				{
					try { WalkType(t, an); } catch { }
					if (cut) break;
				}
				if (cut) break;
			}

			void WalkType(Type t, string an)
			{
				{
					if (t.ContainsGenericParameters) return;
					FieldInfo[] fs;
					try { fs = t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); }
					catch { return; }
					foreach (FieldInfo f in fs)
					{
						if (f.IsLiteral || f.FieldType.IsPointer || f.IsDefined(typeof(ThreadStaticAttribute), false)) continue;
						if (f.FieldType.IsPrimitive || f.FieldType.IsEnum) continue;
						object v;
						try { v = f.GetValue(null); } catch { continue; }
						if (v == null) continue;
						long before = total;
						if (v.GetType().IsValueType) WalkStructFields(v, todo, t.Name + "." + f.Name);
						else todo.Push(new KeyValuePair<object, string>(v, t.Name + "." + f.Name));
						Drain();
						long got = total - before;
						if (got > 0)
						{
							string root = an + ": " + t.Name + "." + f.Name;
							byRoot[root] = got;
						}
						if (cut) break;
					}
				}
			}

			void Drain()
			{
				while (todo.Count > 0)
				{
					if ((seen.Count & 0xffff) == 0 && sw.Elapsed.TotalSeconds > maxSeconds) { cut = true; todo.Clear(); return; }
					KeyValuePair<object, string> item = todo.Pop();
					object o = item.Key;
					string via = item.Value;
					Type t = o.GetType();
					TypeInfo ti = Info(t);
					if (ti.Skip) continue;
					if (ti.Leaf && !t.IsArray)
					{
						Add(t, ti.Size);
						continue;
					}
					if (!seen.Add(o)) continue;
					if (t.IsArray)
					{
						Array a = (Array)o;
						Type et = t.GetElementType();
						long len = a.LongLength;
						if (et.IsPrimitive || et.IsEnum || et.IsPointer)
						{
							long bytes = 24 + len * PrimSize(et.IsEnum ? Enum.GetUnderlyingType(et) : et);
							Add(t, bytes);
							byOwner.TryGetValue(via, out long had);
							byOwner[via] = had + bytes;
							continue;
						}
						if (et.IsValueType)
						{
							TypeInfo ei = Info(et);
							Add(t, 24 + len * ei.Size);
							if (!ei.Leaf) foreach (object e in a) WalkStructFields(e, todo, via + "[]");
							continue;
						}
						Add(t, 24 + len * 8);
						foreach (object e in a) if (e != null) todo.Push(new KeyValuePair<object, string>(e, via + "[]"));
						continue;
					}
					if (o is string s) { Add(t, 22 + 2L * s.Length); continue; }
					Add(t, ti.Size);
					foreach (FieldInfo f in ti.RefFields)
					{
						object v;
						try { v = f.GetValue(o); } catch { continue; }
						if (v == null) continue;
						if (f.FieldType.IsValueType) WalkStructFields(v, todo, Name(t) + "." + f.Name);
						else todo.Push(new KeyValuePair<object, string>(v, Name(t) + "." + f.Name));
					}
				}
			}

			List<string> lines = new List<string>();
			long gc = GC.GetTotalMemory(false);
			lines.Add(string.Format(CultureInfo.InvariantCulture, "heap by type: {0:0.00} GiB reached from static fields ({1:0.00} GiB live by the GC), {2:N0} objects, {3:0} s{4}",
				total / 1073741824.0, gc / 1073741824.0, seen.Count, sw.Elapsed.TotalSeconds, cut ? ", cut short by the time limit" : ""));
			foreach (var e in byType.OrderByDescending(x => x.Value[0]).Take(30))
			{
				lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,8:0.0} MiB  {1,11:N0} x  {2}", e.Value[0] / 1048576.0, e.Value[1], Name(e.Key)));
			}
			lines.Add("arrays of numbers (pixels, sound, vertex data) by the field holding them:");
			foreach (var e in byOwner.OrderByDescending(x => x.Value).Take(12))
			{
				lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,8:0.0} MiB  {1}", e.Value / 1048576.0, e.Key));
			}
			lines.Add("heap by root (a root gets what no earlier root already reached):");
			foreach (var e in byRoot.OrderByDescending(x => x.Value).Take(15))
			{
				lines.Add(string.Format(CultureInfo.InvariantCulture, "  {0,8:0.0} MiB  {1}", e.Value / 1048576.0, e.Key));
			}
			foreach (string l in lines) log(l);
			return lines;
		}

		private static void WalkStructFields(object boxed, Stack<KeyValuePair<object, string>> todo, string via)
		{
			TypeInfo ti = Info(boxed.GetType());
			if (ti.Leaf || ti.Skip) return;
			foreach (FieldInfo f in ti.RefFields)
			{
				object v;
				try { v = f.GetValue(boxed); } catch { continue; }
				if (v == null) continue;
				if (f.FieldType.IsValueType) WalkStructFields(v, todo, via + "." + f.Name);
				else todo.Push(new KeyValuePair<object, string>(v, Name(boxed.GetType()) + "." + f.Name));
			}
		}

		private static TypeInfo Info(Type t)
		{
			if (infos.TryGetValue(t, out TypeInfo ti)) return ti;
			ti = new TypeInfo();
			infos.Add(t, ti);
			if (typeof(MemberInfo).IsAssignableFrom(t) || typeof(Assembly).IsAssignableFrom(t) || typeof(Module).IsAssignableFrom(t)
				|| typeof(System.Threading.Thread).IsAssignableFrom(t) || t.IsPointer || t == typeof(IntPtr) || t == typeof(UIntPtr))
			{
				ti.Skip = !t.IsValueType;
				ti.Leaf = true;
				ti.Size = 8;
				ti.RefFields = new FieldInfo[0];
				return ti;
			}
			if (t.IsArray)
			{
				ti.RefFields = new FieldInfo[0];
				ti.Leaf = false;
				return ti;
			}
			List<FieldInfo> refs = new List<FieldInfo>();
			long size = 0;
			try
			{
			for (Type b = t; b != null && b != typeof(object) && b != typeof(ValueType); b = b.BaseType)
			{
				foreach (FieldInfo f in b.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
				{
					Type ft = f.FieldType;
					if (ft.IsPrimitive || ft.IsEnum || ft.IsPointer) { size += PrimSize(ft.IsEnum ? Enum.GetUnderlyingType(ft) : ft); continue; }
					if (ft.IsValueType)
					{
						TypeInfo fi = Info(ft);
						size += fi.Size;
						if (!fi.Leaf) refs.Add(f);
						continue;
					}
					size += 8;
					refs.Add(f);
				}
			}
			}
			catch
			{
				// a field's type can't be loaded (a plugin's missing dependency): leave the object out
				ti.Skip = !t.IsValueType;
				ti.Leaf = true;
				ti.Size = 8;
				ti.RefFields = new FieldInfo[0];
				return ti;
			}
			size = (size + 7) / 8 * 8;
			ti.Size = t.IsValueType ? Math.Max(1, size) : Math.Max(24, size + 16);
			ti.RefFields = refs.ToArray();
			ti.Leaf = refs.Count == 0;
			return ti;
		}

		private static long PrimSize(Type t)
		{
			if (t == typeof(byte) || t == typeof(sbyte) || t == typeof(bool)) return 1;
			if (t == typeof(short) || t == typeof(ushort) || t == typeof(char)) return 2;
			if (t == typeof(int) || t == typeof(uint) || t == typeof(float)) return 4;
			return 8;
		}

		private static string Name(Type t)
		{
			if (t.IsArray) return Name(t.GetElementType()) + "[]";
			if (!t.IsGenericType) return t.Name;
			int tick = t.Name.IndexOf('`');
			StringBuilder b = new StringBuilder(tick < 0 ? t.Name : t.Name.Substring(0, tick));
			b.Append('<').Append(string.Join(", ", t.GetGenericArguments().Select(Name))).Append('>');
			return b.ToString();
		}
	}
}
