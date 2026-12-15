// OpenBVE VR: reads one skinned mesh from a binary glTF (.glb) file.
// Only what the hand model needs: one mesh primitive with positions, normals, JOINTS_0, WEIGHTS_0 and indices,
// and one skin. Matrices are column-major doubles (glTF's convention: column vectors).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace OpenBveVr
{
	public sealed class GlbSkinnedMesh
	{
		/// <summary>Vertex positions, xyz per vertex.</summary>
		public float[] Positions;
		/// <summary>Vertex normals, xyz per vertex.</summary>
		public float[] Normals;
		/// <summary>Four joint indices per vertex (indices into JointNames).</summary>
		public float[] Joints;
		/// <summary>Four weights per vertex.</summary>
		public float[] Weights;
		/// <summary>Triangle list.</summary>
		public uint[] Indices;
		/// <summary>Joint names, in the skin's order.</summary>
		public string[] JointNames;
		/// <summary>Each joint's bind pose in model space (column-major 4x4).</summary>
		public double[][] JointBind;
		/// <summary>Each joint's inverse bind matrix (column-major 4x4).</summary>
		public double[][] InverseBind;
		/// <summary>Licence and author notes from the file, if any.</summary>
		public string Credit = "";

		public int VertexCount => Positions.Length / 3;

		/// <summary>Finds a joint by name, or -1.</summary>
		public int Joint(string name) => Array.IndexOf(JointNames, name);

		public static GlbSkinnedMesh Load(string path)
		{
			byte[] data = File.ReadAllBytes(path);
			if (data.Length < 20 || BitConverter.ToUInt32(data, 0) != 0x46546C67)
			{
				throw new InvalidDataException("not a binary glTF file");
			}
			int jsonLength = BitConverter.ToInt32(data, 12);
			string json = Encoding.UTF8.GetString(data, 20, jsonLength);
			int binStart = 20 + jsonLength + 8;
			JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
			Dictionary<string, object> root = (Dictionary<string, object>)serializer.DeserializeObject(json);
			Reader r = new Reader(root, data, binStart);

			GlbSkinnedMesh mesh = new GlbSkinnedMesh();
			if (root.TryGetValue("asset", out object asset) && asset is Dictionary<string, object> a && a.TryGetValue("extras", out object extras) && extras is Dictionary<string, object> ex)
			{
				foreach (KeyValuePair<string, object> kv in ex)
				{
					mesh.Credit += kv.Key + ": " + kv.Value + "; ";
				}
			}

			object[] nodes = (object[])root["nodes"];
			object[] meshes = (object[])root["meshes"];
			object[] skins = (object[])root["skins"];
			// The first node that has both a mesh and a skin.
			int meshIndex = -1, skinIndex = -1;
			foreach (object n in nodes)
			{
				Dictionary<string, object> node = (Dictionary<string, object>)n;
				if (node.ContainsKey("mesh") && node.ContainsKey("skin"))
				{
					meshIndex = Convert.ToInt32(node["mesh"]);
					skinIndex = Convert.ToInt32(node["skin"]);
					break;
				}
			}
			if (meshIndex < 0)
			{
				throw new InvalidDataException("no skinned mesh");
			}
			Dictionary<string, object> primitive = (Dictionary<string, object>)((object[])((Dictionary<string, object>)meshes[meshIndex])["primitives"])[0];
			Dictionary<string, object> attributes = (Dictionary<string, object>)primitive["attributes"];
			mesh.Positions = r.Floats(Convert.ToInt32(attributes["POSITION"]), 3);
			mesh.Normals = r.Floats(Convert.ToInt32(attributes["NORMAL"]), 3);
			mesh.Joints = r.Floats(Convert.ToInt32(attributes["JOINTS_0"]), 4);
			mesh.Weights = r.Floats(Convert.ToInt32(attributes["WEIGHTS_0"]), 4);
			float[] indices = r.Floats(Convert.ToInt32(primitive["indices"]), 1);
			mesh.Indices = new uint[indices.Length];
			for (int i = 0; i < indices.Length; i++)
			{
				mesh.Indices[i] = (uint)indices[i];
			}

			// Node world (model) transforms, following the parent links.
			int[] parent = new int[nodes.Length];
			for (int i = 0; i < parent.Length; i++) parent[i] = -1;
			for (int i = 0; i < nodes.Length; i++)
			{
				Dictionary<string, object> node = (Dictionary<string, object>)nodes[i];
				if (node.TryGetValue("children", out object c))
				{
					foreach (object child in (object[])c)
					{
						parent[Convert.ToInt32(child)] = i;
					}
				}
			}
			double[][] world = new double[nodes.Length][];
			double[] World(int i)
			{
				if (world[i] != null) return world[i];
				double[] local = LocalMatrix((Dictionary<string, object>)nodes[i]);
				world[i] = parent[i] >= 0 ? Mat4.Multiply(World(parent[i]), local) : local;
				return world[i];
			}

			Dictionary<string, object> skin = (Dictionary<string, object>)skins[skinIndex];
			object[] jointNodes = (object[])skin["joints"];
			mesh.JointNames = new string[jointNodes.Length];
			mesh.JointBind = new double[jointNodes.Length][];
			mesh.InverseBind = new double[jointNodes.Length][];
			float[] ibm = skin.ContainsKey("inverseBindMatrices") ? r.Floats(Convert.ToInt32(skin["inverseBindMatrices"]), 16) : null;
			for (int j = 0; j < jointNodes.Length; j++)
			{
				int n = Convert.ToInt32(jointNodes[j]);
				Dictionary<string, object> node = (Dictionary<string, object>)nodes[n];
				mesh.JointNames[j] = node.TryGetValue("name", out object name) ? (string)name : "joint" + j;
				mesh.JointBind[j] = World(n);
				double[] inv = new double[16];
				if (ibm != null)
				{
					for (int k = 0; k < 16; k++) inv[k] = ibm[j * 16 + k];
				}
				else
				{
					inv = Mat4.Invert(mesh.JointBind[j]);
				}
				mesh.InverseBind[j] = inv;
			}
			return mesh;
		}

		private static double[] LocalMatrix(Dictionary<string, object> node)
		{
			if (node.TryGetValue("matrix", out object m))
			{
				object[] v = (object[])m;
				double[] result = new double[16];
				for (int i = 0; i < 16; i++) result[i] = Convert.ToDouble(v[i]);
				return result;
			}
			double[] t = Vec(node, "translation", new double[] { 0, 0, 0 });
			double[] q = Vec(node, "rotation", new double[] { 0, 0, 0, 1 });
			double[] s = Vec(node, "scale", new double[] { 1, 1, 1 });
			return Mat4.FromTrs(t, q, s);
		}

		private static double[] Vec(Dictionary<string, object> node, string key, double[] fallback)
		{
			if (!node.TryGetValue(key, out object value))
			{
				return fallback;
			}
			object[] v = (object[])value;
			double[] result = new double[v.Length];
			for (int i = 0; i < v.Length; i++) result[i] = Convert.ToDouble(v[i]);
			return result;
		}

		/// <summary>Reads accessors from the binary chunk.</summary>
		private sealed class Reader
		{
			private readonly object[] accessors, bufferViews;
			private readonly byte[] data;
			private readonly int binStart;

			internal Reader(Dictionary<string, object> root, byte[] data, int binStart)
			{
				accessors = (object[])root["accessors"];
				bufferViews = (object[])root["bufferViews"];
				this.data = data;
				this.binStart = binStart;
			}

			/// <summary>Any accessor as floats (integers converted; normalized integer weights scaled to 0..1).</summary>
			internal float[] Floats(int index, int components)
			{
				Dictionary<string, object> a = (Dictionary<string, object>)accessors[index];
				Dictionary<string, object> view = (Dictionary<string, object>)bufferViews[Convert.ToInt32(a["bufferView"])];
				int count = Convert.ToInt32(a["count"]);
				int type = Convert.ToInt32(a["componentType"]);
				bool normalized = a.TryGetValue("normalized", out object nz) && (bool)nz;
				int size = type == 5126 || type == 5125 ? 4 : type == 5123 || type == 5122 ? 2 : 1;
				int offset = binStart + (view.TryGetValue("byteOffset", out object vo) ? Convert.ToInt32(vo) : 0) + (a.TryGetValue("byteOffset", out object ao) ? Convert.ToInt32(ao) : 0);
				int stride = view.TryGetValue("byteStride", out object st) ? Convert.ToInt32(st) : size * components;
				float[] result = new float[count * components];
				for (int i = 0; i < count; i++)
				{
					for (int c = 0; c < components; c++)
					{
						int p = offset + i * stride + c * size;
						float v;
						switch (type)
						{
							case 5126: v = BitConverter.ToSingle(data, p); break;
							case 5125: v = BitConverter.ToUInt32(data, p); break;
							case 5123: v = BitConverter.ToUInt16(data, p); if (normalized) v /= 65535f; break;
							case 5122: v = BitConverter.ToInt16(data, p); if (normalized) v = Math.Max(v / 32767f, -1f); break;
							case 5121: v = data[p]; if (normalized) v /= 255f; break;
							case 5120: v = (sbyte)data[p]; if (normalized) v = Math.Max(v / 127f, -1f); break;
							default: throw new InvalidDataException("component type " + type);
						}
						result[i * components + c] = v;
					}
				}
				return result;
			}
		}
	}

	/// <summary>4x4 matrices as column-major double[16], for column vectors (v' = M v).</summary>
	public static class Mat4
	{
		public static double[] Identity() => new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

		public static double[] Multiply(double[] a, double[] b)
		{
			double[] r = new double[16];
			MultiplyInto(a, b, r);
			return r;
		}

		/// <summary>r = a * b without allocating. r must not be a or b.</summary>
		public static void MultiplyInto(double[] a, double[] b, double[] r)
		{
			for (int c = 0; c < 4; c++)
			{
				for (int row = 0; row < 4; row++)
				{
					r[c * 4 + row] = a[row] * b[c * 4] + a[4 + row] * b[c * 4 + 1] + a[8 + row] * b[c * 4 + 2] + a[12 + row] * b[c * 4 + 3];
				}
			}
		}

		public static double[] FromTrs(double[] t, double[] q, double[] s)
		{
			double x = q[0], y = q[1], z = q[2], w = q[3];
			return new[]
			{
				(1 - 2 * (y * y + z * z)) * s[0], 2 * (x * y + z * w) * s[0], 2 * (x * z - y * w) * s[0], 0,
				2 * (x * y - z * w) * s[1], (1 - 2 * (x * x + z * z)) * s[1], 2 * (y * z + x * w) * s[1], 0,
				2 * (x * z + y * w) * s[2], 2 * (y * z - x * w) * s[2], (1 - 2 * (x * x + y * y)) * s[2], 0,
				t[0], t[1], t[2], 1
			};
		}

		/// <summary>Rotation by angle (radians, right-hand rule) about a unit axis through a pivot point.</summary>
		public static double[] RotationAbout(double px, double py, double pz, double ax, double ay, double az, double angle)
		{
			double[] m = new double[16];
			RotationAboutInto(px, py, pz, ax, ay, az, angle, m);
			return m;
		}

		/// <summary>RotationAbout without allocating.</summary>
		public static void RotationAboutInto(double px, double py, double pz, double ax, double ay, double az, double angle, double[] m)
		{
			double c = Math.Cos(angle), s = Math.Sin(angle), k = 1 - c;
			m[0] = c + ax * ax * k; m[1] = ay * ax * k + az * s; m[2] = az * ax * k - ay * s; m[3] = 0;
			m[4] = ax * ay * k - az * s; m[5] = c + ay * ay * k; m[6] = az * ay * k + ax * s; m[7] = 0;
			m[8] = ax * az * k + ay * s; m[9] = ay * az * k - ax * s; m[10] = c + az * az * k; m[11] = 0;
			// translation so that the pivot stays put: p - R p
			m[12] = px - (m[0] * px + m[4] * py + m[8] * pz);
			m[13] = py - (m[1] * px + m[5] * py + m[9] * pz);
			m[14] = pz - (m[2] * px + m[6] * py + m[10] * pz);
			m[15] = 1;
		}

		public static void TransformPoint(double[] m, double x, double y, double z, out double rx, out double ry, out double rz)
		{
			rx = m[0] * x + m[4] * y + m[8] * z + m[12];
			ry = m[1] * x + m[5] * y + m[9] * z + m[13];
			rz = m[2] * x + m[6] * y + m[10] * z + m[14];
		}

		public static double[] Invert(double[] m)
		{
			double[] inv = new double[16];
			inv[0] = m[5] * m[10] * m[15] - m[5] * m[11] * m[14] - m[9] * m[6] * m[15] + m[9] * m[7] * m[14] + m[13] * m[6] * m[11] - m[13] * m[7] * m[10];
			inv[4] = -m[4] * m[10] * m[15] + m[4] * m[11] * m[14] + m[8] * m[6] * m[15] - m[8] * m[7] * m[14] - m[12] * m[6] * m[11] + m[12] * m[7] * m[10];
			inv[8] = m[4] * m[9] * m[15] - m[4] * m[11] * m[13] - m[8] * m[5] * m[15] + m[8] * m[7] * m[13] + m[12] * m[5] * m[11] - m[12] * m[7] * m[9];
			inv[12] = -m[4] * m[9] * m[14] + m[4] * m[10] * m[13] + m[8] * m[5] * m[14] - m[8] * m[6] * m[13] - m[12] * m[5] * m[10] + m[12] * m[6] * m[9];
			inv[1] = -m[1] * m[10] * m[15] + m[1] * m[11] * m[14] + m[9] * m[2] * m[15] - m[9] * m[3] * m[14] - m[13] * m[2] * m[11] + m[13] * m[3] * m[10];
			inv[5] = m[0] * m[10] * m[15] - m[0] * m[11] * m[14] - m[8] * m[2] * m[15] + m[8] * m[3] * m[14] + m[12] * m[2] * m[11] - m[12] * m[3] * m[10];
			inv[9] = -m[0] * m[9] * m[15] + m[0] * m[11] * m[13] + m[8] * m[1] * m[15] - m[8] * m[3] * m[13] - m[12] * m[1] * m[11] + m[12] * m[3] * m[9];
			inv[13] = m[0] * m[9] * m[14] - m[0] * m[10] * m[13] - m[8] * m[1] * m[14] + m[8] * m[2] * m[13] + m[12] * m[1] * m[10] - m[12] * m[2] * m[9];
			inv[2] = m[1] * m[6] * m[15] - m[1] * m[7] * m[14] - m[5] * m[2] * m[15] + m[5] * m[3] * m[14] + m[13] * m[2] * m[7] - m[13] * m[3] * m[6];
			inv[6] = -m[0] * m[6] * m[15] + m[0] * m[7] * m[14] + m[4] * m[2] * m[15] - m[4] * m[3] * m[14] - m[12] * m[2] * m[7] + m[12] * m[3] * m[6];
			inv[10] = m[0] * m[5] * m[15] - m[0] * m[7] * m[13] - m[4] * m[1] * m[15] + m[4] * m[3] * m[13] + m[12] * m[1] * m[7] - m[12] * m[3] * m[5];
			inv[14] = -m[0] * m[5] * m[14] + m[0] * m[6] * m[13] + m[4] * m[1] * m[14] - m[4] * m[2] * m[13] - m[12] * m[1] * m[6] + m[12] * m[2] * m[5];
			inv[3] = -m[1] * m[6] * m[11] + m[1] * m[7] * m[10] + m[5] * m[2] * m[11] - m[5] * m[3] * m[10] - m[9] * m[2] * m[7] + m[9] * m[3] * m[6];
			inv[7] = m[0] * m[6] * m[11] - m[0] * m[7] * m[10] - m[4] * m[2] * m[11] + m[4] * m[3] * m[10] + m[8] * m[2] * m[7] - m[8] * m[3] * m[6];
			inv[11] = -m[0] * m[5] * m[11] + m[0] * m[7] * m[9] + m[4] * m[1] * m[11] - m[4] * m[3] * m[9] - m[8] * m[1] * m[7] + m[8] * m[3] * m[5];
			inv[15] = m[0] * m[5] * m[10] - m[0] * m[6] * m[9] - m[4] * m[1] * m[10] + m[4] * m[2] * m[9] + m[8] * m[1] * m[6] - m[8] * m[2] * m[5];
			double det = m[0] * inv[0] + m[1] * inv[4] + m[2] * inv[8] + m[3] * inv[12];
			if (Math.Abs(det) < 1e-300)
			{
				return Identity();
			}
			for (int i = 0; i < 16; i++) inv[i] /= det;
			return inv;
		}
	}
}
