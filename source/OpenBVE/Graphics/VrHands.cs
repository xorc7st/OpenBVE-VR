// OpenBVE VR: the player's two hands, following the Touch controllers.
// The hand is the WebXR "generic-hand" right hand (MIT licence, Data/VrHands), a skinned mesh with the
// 25 OpenXR hand joints. Fingers are posed from the controller (grip, trigger, thumb touch) by bending each
// finger chain at its joints; the vertices follow their joints on the GPU (4 weights per vertex).
// The left hand is the right hand mirrored in the grip space's x.
using System;
using System.IO;
using LibRender2;
using OpenBveApi.Math;
using OpenBveVr;
using OpenTK.Graphics.OpenGL;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrHands
	{
		private const string ModelFolder = "VrHands", ModelFile = "right.glb";

		/// <summary>Moves the model into the OpenXR grip space. The model's axes already match the grip's
		/// (fingers -y, palm facing -x, thumb towards -z); this puts the handle (grip origin) inside the fist.</summary>
		private static readonly double[] ModelOffset = { -0.012, 0.0, -0.015 };
		/// <summary>Bend at the knuckle, middle and end joints for a relaxed open hand and a full fist (radians).
		/// The fist values wrap the fingers round the Touch handle (checked with a skinned drawing).</summary>
		private static readonly double[] BendOpen = { 0.10, 0.15, 0.08 };
		private static readonly double[] BendFist = { 1.60, 1.10, 0.80 };
		/// <summary>How far the thumb lifts off the controller face when it isn't touching (radians).</summary>
		private const double ThumbLift = 0.75;

		private static readonly float[] SkinColour = { 0.80f, 0.60f, 0.49f };

		// ---- Model ----
		private static GlbSkinnedMesh model;
		private static bool modelFailed;
		private static int jointCount;
		private static int[][] fingerChains;   // per finger: metacarpal, proximal, intermediate, distal, tip
		private static double[] tipMesh;       // the index fingertip, mesh space
		private static int[] thumbChain;       // metacarpal, proximal, distal, tip
		private static double[][] jointPosition;
		private static double[][] fingerBendAxis;
		private static double[] thumbBendAxis, thumbLiftAxis, palmAxis;

		// ---- Per frame ----
		private static readonly double[][][] skin = new double[2][][];
		private static readonly double[][] placement = new double[2][];
		private static readonly bool[] visible = new bool[2];
		// the hand model couldn't be loaded: no hands to see, but the fingertips still press things, from the controllers' own
		// place (DESIGN §17.44)
		private static readonly bool[] bare = new bool[2], barePointing = new bool[2];
		private static readonly Vector3[] bareTip = new Vector3[2];
		/// <summary>The index fingertip of a pointing right hand in the grip's frame, as the hand model has it (the left's is
		/// its mirror image). The self-test checks it against the model.</summary>
		internal static readonly Vector3 TipInGrip = new Vector3(-0.002, -0.121, -0.027);
		private static readonly double[] curlIndex = new double[2], curlFingers = new double[2], thumbRest = new double[2];
		private static Vector3 lightDirection = new Vector3(0, 1, 0);

		// ---- GL ----
		private static int program, vao, vbo, ebo, indexCount;
		private static int uProjection, uBones, uNormals, uLight, uColour, uAmbient;
		private static bool glFailed;
		private static float[] boneData, normalData;
		private static readonly float[] projectionData = new float[16];

		internal static bool AnyVisible => visible[0] || visible[1];

		internal static string StatusText => (visible[0] ? "L" : "-") + (visible[1] ? "R" : "-");

		internal delegate void GripToWorld(double px, double py, double pz, double qx, double qy, double qz, double qw,
			out Vector3 position, out Vector3 axisX, out Vector3 axisY, out Vector3 axisZ);

		private static bool EnsureModel()
		{
			if (model != null)
			{
				return true;
			}
			if (modelFailed)
			{
				return false;
			}
			string path = Path.Combine(Path.Combine(Program.FileSystem.DataFolder, ModelFolder), ModelFile);
			try
			{
				GlbSkinnedMesh m = GlbSkinnedMesh.Load(path);
				jointCount = m.JointNames.Length;
				jointPosition = new double[jointCount][];
				for (int j = 0; j < jointCount; j++)
				{
					double[] b = m.JointBind[j];
					jointPosition[j] = new[] { b[12], b[13], b[14] };
				}
				int J(string name)
				{
					int i = m.Joint(name);
					if (i < 0) throw new InvalidDataException("joint " + name + " missing");
					return i;
				}
				string[] fingers = { "index-finger", "middle-finger", "ring-finger", "pinky-finger" };
				fingerChains = new int[4][];
				for (int f = 0; f < 4; f++)
				{
					fingerChains[f] = new[] { J(fingers[f] + "-metacarpal"), J(fingers[f] + "-phalanx-proximal"), J(fingers[f] + "-phalanx-intermediate"), J(fingers[f] + "-phalanx-distal"), J(fingers[f] + "-tip") };
				}
				thumbChain = new[] { J("thumb-metacarpal"), J("thumb-phalanx-proximal"), J("thumb-phalanx-distal"), J("thumb-tip") };

				// Palm normal (out of the palm): from the wrist across the index and little finger knuckles.
				double[] wrist = jointPosition[J("wrist")];
				double[] palm = Normalize(Cross(Sub(jointPosition[fingerChains[0][1]], wrist), Sub(jointPosition[fingerChains[3][1]], wrist)));
				if (palm[0] > 0) palm = Scale(palm, -1);
				palmAxis = palm;
				fingerBendAxis = new double[4][];
				for (int f = 0; f < 4; f++)
				{
					double[] d = Normalize(Sub(jointPosition[fingerChains[f][2]], jointPosition[fingerChains[f][1]]));
					fingerBendAxis[f] = Normalize(Cross(d, palm));
				}
				double[] td = Normalize(Sub(jointPosition[thumbChain[2]], jointPosition[thumbChain[1]]));
				thumbBendAxis = Normalize(Cross(td, palm));
				thumbLiftAxis = Normalize(Cross(td, new double[] { 0, 0, -1 }));
				for (int h = 0; h < 2; h++)
				{
					skin[h] = new double[jointCount][];
					for (int j = 0; j < jointCount; j++) skin[h][j] = new double[16];
					placement[h] = new double[16];
				}
				posed = new double[jointCount][];
				bindFix = new double[jointCount][];
				posedSet = new bool[jointCount];
				for (int j = 0; j < jointCount; j++)
				{
					posed[j] = new double[16];
					bindFix[j] = Mat4.Multiply(m.JointBind[j], m.InverseBind[j]);
				}
				// The index fingertip in the mesh's own space (what the skin matrices take): the tip joint's skeleton
				// position carried back through the bind fix, which is the identity when the file's bind matrices agree.
				{
					int tip = fingerChains[0][4];
					double[] inv = Mat4.Invert(bindFix[tip]), b = jointPosition[tip];
					tipMesh = new[]
					{
						inv[0] * b[0] + inv[4] * b[1] + inv[8] * b[2] + inv[12],
						inv[1] * b[0] + inv[5] * b[1] + inv[9] * b[2] + inv[13],
						inv[2] * b[0] + inv[6] * b[1] + inv[10] * b[2] + inv[14]
					};
					double off = Math.Sqrt(Math.Pow(tipMesh[0] - b[0], 2) + Math.Pow(tipMesh[1] - b[1], 2) + Math.Pow(tipMesh[2] - b[2], 2));
					// The tip joint sits inside the finger pad: move the touch point out along the finger to the skin's end,
					// so a press lands where the finger is seen to touch.
					double[] d0 = jointPosition[fingerChains[0][3]];
					double[] dir = Normalize(Sub(b, d0));
					double reach = 0;
					for (int i = 0; i < m.Positions.Length; i += 3)
					{
						double vx = m.Positions[i] - tipMesh[0], vy = m.Positions[i + 1] - tipMesh[1], vz = m.Positions[i + 2] - tipMesh[2];
						if (vx * vx + vy * vy + vz * vz < 0.02 * 0.02)
						{
							reach = Math.Max(reach, vx * dir[0] + vy * dir[1] + vz * dir[2]);
						}
					}
					for (int k = 0; k < 3; k++) tipMesh[k] += dir[k] * reach;
					off += reach;
					Program.FileSystem.AppendToLogFile("VR: index fingertip at " + string.Join(", ", Array.ConvertAll(b, x => x.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))) +
					                                   " in the hand model; touch point moved " + (off * 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " mm out to the skin's end).");
				}
				boneData = new float[jointCount * 16];
				normalData = new float[jointCount * 9];
				model = m;
				Program.FileSystem.AppendToLogFile("VR: hand model " + ModelFile + " loaded (" + m.VertexCount + " vertices, " + m.Indices.Length / 3 + " triangles, " + jointCount + " joints).");
				return true;
			}
			catch (Exception ex)
			{
				modelFailed = true;
				Program.FileSystem.AppendToLogFile("VR: hands disabled, could not load " + path + ": " + ex.Message);
				VrNotice.Show("The hands can't be shown: a file is missing.\nRun the OpenBVE VR Setup again to repair it.", 12.0);
				return false;
			}
		}

		// A hand held on a cab handle (VrCabHandle): drawn at the handle's grip instead of the controller.
		private static readonly bool[] locked = new bool[2];
		private static readonly Vector3[] lockP = new Vector3[2], lockX = new Vector3[2], lockY = new Vector3[2], lockZ = new Vector3[2];

		private static readonly double[][] lockPose = { new[] { 1.0, 1.0, 1.0 }, new[] { 1.0, 1.0, 1.0 } };

		/// <summary>How the hand closes on what it holds: index curl, the other three fingers' curl, the thumb (0..1).</summary>
		internal static readonly double[] Fist = { 1.0, 1.0, 1.0 };
		/// <summary>A key held between the thumb and the side of the bent index (SMEE reverser key): the other fingers
		/// tucked in, the index half bent, the thumb pressed on.</summary>
		internal static readonly double[] Pinch = { 0.6, 0.95, 0.75 };

		internal static void SetLock(int hand, Vector3 position, Vector3 x, Vector3 y, Vector3 z, double[] pose = null)
		{
			locked[hand] = true;
			lockP[hand] = position; lockX[hand] = x; lockY[hand] = y; lockZ[hand] = z;
			lockPose[hand] = pose ?? Fist;
		}

		internal static void ClearLock(int hand)
		{
			locked[hand] = false;
		}

		// ---- the door key (VrKey), held as you hold a key: its bow pinched between the thumb pad and the side of the bent
		// index finger, the shank out along the thumb ----

		/// <summary>The hand on the door key: the index bent round under the bow, the thumb pressed down on it, the other
		/// fingers tucked in.</summary>
		internal static readonly double[] KeyPinch = { 0.85, 1.0, 1.0 };

		private static readonly bool[] onKey = new bool[2];
		private static readonly Vector3[] keyP = new Vector3[2], keyX = new Vector3[2], keyY = new Vector3[2], keyZ = new Vector3[2];
		private static readonly bool[] keyPosed = new bool[2];
		private static bool keyGripKnown;
		// the pinch, in a right hand's grip frame at real size (metres; x y z: the controller's grip axes)
		private static Vector3 keyHold = new Vector3(0.0, 0.0, -0.035), keyAcross = new Vector3(1, 0, 0), keyAlong = new Vector3(0, 0, -1);
		/// <summary>The gap between the thumb pad and the side of the index finger in the pinch (metres, joint centres), and
		/// how far the thumb pad is from where it was wanted.</summary>
		internal static double KeyPinchGap, KeyPinchMiss;
		/// <summary>The thumb's angles in the key pinch (PoseHand's thumbAngles).</summary>
		private static double[] keyThumb;

		/// <summary>Where the pinch is in a right hand's grip frame at real size: the point between the thumb pad and the
		/// index finger's side, the direction from the index to the thumb (across the bow), and the thumb's direction (the
		/// way the shank points). From the hand model, posed as KeyPinch; a plain guess if it won't load.</summary>
		private static void KnowKeyGrip()
		{
			if (keyGripKnown || !EnsureModel()) return;
			keyGripKnown = true;
			double[][] scratch = new double[jointCount][];
			for (int j = 0; j < jointCount; j++) scratch[j] = new double[16];
			Vector3 P(int j)
			{
				double[] m = posedSet[j] ? posed[j] : identity, b = jointPosition[j];
				return new Vector3(
					m[0] * b[0] + m[4] * b[1] + m[8] * b[2] + m[12] + ModelOffset[0],
					m[1] * b[0] + m[5] * b[1] + m[9] * b[2] + m[13] + ModelOffset[1],
					m[2] * b[0] + m[6] * b[1] + m[10] * b[2] + m[14] + ModelOffset[2]);
			}
			// The thumb that pinches: its pad on the side of the bent index's middle bone, a finger's thickness, the bow and
			// the thumb's thickness away (about 19 mm between the joints' centres), found by searching the thumb's angles.
			PoseHand(scratch, KeyPinch[0], KeyPinch[1], KeyPinch[2]);
			Vector3 indexMiddle = 0.5 * (P(fingerChains[0][2]) + P(fingerChains[0][3]));
			Vector3 radial = new Vector3(fingerBendAxis[0][0], fingerBendAxis[0][1], fingerBendAxis[0][2]);
			Vector3 thumbBase = P(thumbChain[1]);
			if (Vector3.Dot(radial, thumbBase - indexMiddle) < 0) radial = -radial;
			Vector3 target = indexMiddle + radial * 0.019;
			double[] a = { 0.0, 0.0, 0.15, 0.35 }, lo = { -1.6, -1.6, -0.6, -0.4 }, hi = { 1.6, 1.6, 1.2, 1.5 };
			double Miss(double[] t)
			{
				PoseHand(scratch, KeyPinch[0], KeyPinch[1], KeyPinch[2], t);
				Vector3 pad = 0.5 * (P(thumbChain[2]) + P(thumbChain[3]));
				// a little for bending far from rest, so of the poses that reach, the most natural wins
				return (pad - target).Norm() + 0.002 * (Math.Abs(t[0]) + Math.Abs(t[1]) + Math.Abs(t[2] - 0.15) + Math.Abs(t[3] - 0.35));
			}
			double best = Miss(a);
			for (double step = 0.4; step > 0.002; step *= 0.5)
			{
				bool better = true;
				while (better)
				{
					better = false;
					for (int i = 0; i < 4; i++)
					{
						foreach (double sgn in new[] { 1.0, -1.0 })
						{
							double[] t = (double[])a.Clone();
							t[i] = Math.Max(lo[i], Math.Min(hi[i], t[i] + sgn * step));
							double m = Miss(t);
							if (m < best - 1e-7) { best = m; a = t; better = true; }
						}
					}
				}
			}
			keyThumb = a;
			PoseHand(scratch, KeyPinch[0], KeyPinch[1], KeyPinch[2], keyThumb);
			Vector3 thumbPad = 0.5 * (P(thumbChain[2]) + P(thumbChain[3]));
			KeyPinchMiss = (thumbPad - target).Norm();
			Vector3 indexSide = 0.5 * (P(fingerChains[0][2]) + P(fingerChains[0][3]));
			Vector3 across = thumbPad - indexSide;
			KeyPinchGap = across.Norm();
			if (KeyPinchGap < 1e-6) return;
			across /= KeyPinchGap;
			Vector3 along = P(thumbChain[3]) - P(thumbChain[2]);
			along -= across * Vector3.Dot(along, across);
			if (along.NormSquared() < 1e-12) return;
			keyHold = 0.5 * (thumbPad + indexSide);
			keyAcross = across;
			keyAlong = Vector3.Normalize(along);
		}

		// ---- a hand round something it carries or turns: the crew's radio (VrRadio, DESIGN §17.51), the roll signs' key and the
		// front sign's knob (VrRollsign, VrFrontSign, DESIGN §17.53), the camera (VrPhoto, DESIGN §17.56) ----

		/// <summary>A hand round a thing: where that thing's own point is in a right hand's grip frame at real size (the left hand is
		/// its mirror image), the bends of each finger at its three joints, and the thumb's four angles (PoseHand).</summary>
		internal sealed class HandHold
		{
			internal Vector3 At;
			internal double[][] Fingers;
			internal double[] Thumb;
		}

		/// <summary>The left hand's hold and the right one's, found by laying the hand model round the radio's case (DESIGN §17.51).
		/// The right's index finger lies on the talk button, just below the screen; the left holds the radio lower down, its thumb on
		/// the button and its little finger under the radio's foot.</summary>
		internal static readonly HandHold[] RadioHolds =
		{
			new HandHold
			{
				At = new Vector3(-0.025, 0.004, -0.031),
				Fingers = new[] { new[] { 1.35, 0.59, 0.95 }, new[] { 1.38, 0.54, 0.95 }, new[] { 1.26, 0.54, 0.95 }, new[] { 1.25, 1.35, 0.75 } },
				Thumb = new[] { 0.20, -1.24, 0.80, 1.20 }
			},
			new HandHold
			{
				At = new Vector3(-0.025, 0.004, -0.016),
				Fingers = new[] { new[] { 1.35, 0.59, 0.95 }, new[] { 1.38, 0.54, 0.95 }, new[] { 1.26, 0.54, 0.95 }, new[] { 0.95, 0.55, 0.68 } },
				Thumb = new[] { 0.02, -1.46, 0.80, 1.20 }
			}
		};

		/// <summary>The roll signs' key: a fist closed on its sleeve as on the power handle, found by closing the hand model on it
		/// (DESIGN §17.53). At: the middle of the sleeve. CrankAlong: the way it goes through the fist, from the thumb to the little
		/// finger, where the bar comes out.</summary>
		internal static readonly HandHold CrankHold = new HandHold
		{
			At = new Vector3(-0.0080, -0.0140, 0.0008),
			Fingers = new[] { new[] { 1.62, 1.85, 1.15 }, new[] { 1.55, 1.44, 0.92 }, new[] { 1.19, 1.70, 0.49 }, new[] { 0.80, 1.72, 1.07 } },
			Thumb = new[] { -0.21, 0.40, 0.16, 0.99 }
		};
		internal static readonly Vector3 CrankAlong = Vector3.Normalize(new Vector3(-0.0254, -0.2820, 0.9591));

		/// <summary>The camera (VrPhoto, DESIGN §17.56): its grip is as thick as the key's sleeve, so it's the same fist. (One of its
		/// own: Holding tells the two apart by it.)</summary>
		internal static readonly HandHold CameraHold = new HandHold { At = CrankHold.At, Fingers = CrankHold.Fingers, Thumb = CrankHold.Thumb };

		/// <summary>The front sign's knob: the fingertips and the thumb round it. At: the middle of its face. KnobInto: the way into the
		/// wall it's on.</summary>
		internal static readonly HandHold KnobHold = new HandHold
		{
			At = new Vector3(-0.0379, -0.0303, -0.0092),
			Fingers = new[] { new[] { 1.07, 0.82, 0.32 }, new[] { 0.55, 1.20, 0.27 }, new[] { 0.40, 1.20, 0.66 }, new[] { 0.95, 0.80, 0.00 } },
			Thumb = new[] { -0.30, 0.30, 0.88, 0.28 }
		};
		internal static readonly Vector3 KnobInto = Vector3.Normalize(new Vector3(-0.9782, -0.1588, 0.1340));

		/// <summary>What each hand is round (null: nothing); the hold it's drawn in, which goes over into another one little by little;
		/// and how far the hand has closed on it (0 to 1).</summary>
		private static readonly HandHold[] holding = new HandHold[2];
		private static readonly HandHold[] drawnHold = { NoHold(), NoHold() };
		private static readonly double[] held = new double[2];
		/// <summary>It holds something that stays where it is: it's drawn at this grip pose, not at the controller's.</summary>
		private static readonly bool[] fixedHold = new bool[2];
		private static readonly Vector3[] fixedP = new Vector3[2], fixedX = new Vector3[2], fixedY = new Vector3[2], fixedZ = new Vector3[2];

		private static HandHold NoHold() => new HandHold { Fingers = new[] { new double[3], new double[3], new double[3], new double[3] }, Thumb = new double[4] };

		/// <summary>This hand is round something (on), or not round that any more: it's drawn holding it, and its index finger doesn't
		/// point. With `p` it's drawn at that grip pose instead of the controller's (a crank in its hole leads the hand round); at
		/// once, for this frame too.</summary>
		internal static void Holding(int hand, HandHold hold, bool on, Vector3? p = null, Vector3 gx = default(Vector3), Vector3 gy = default(Vector3), Vector3 gz = default(Vector3), double scale = 1.0)
		{
			if (!on && holding[hand] != hold) return; // (it's round something else)
			bool was = fixedHold[hand];
			holding[hand] = on ? hold : null;
			fixedHold[hand] = on && p != null;
			if (!fixedHold[hand])
			{
				if (was) BackToOwn(hand);
				return;
			}
			fixedP[hand] = p.Value; fixedX[hand] = gx; fixedY[hand] = gy; fixedZ[hand] = gz;
			if (visible[hand] && placement[hand] != null && !locked[hand]) Place(hand, p.Value, gx, gy, gz, scale);
		}

		/// <summary>Where the controllers are this frame, and the player's size.</summary>
		private static readonly Vector3[] ownP = new Vector3[2], ownX = new Vector3[2], ownY = new Vector3[2], ownZ = new Vector3[2];
		private static double ownScale = 1.0;

		/// <summary>It has let go of what it was drawn on: back to its controller, in this frame. (It was drawn once more where that was a
		/// frame ago, and a moving train had left that place behind.)</summary>
		private static void BackToOwn(int hand)
		{
			if (visible[hand] && placement[hand] != null && !locked[hand]) Place(hand, ownP[hand], ownX[hand], ownY[hand], ownZ[hand], ownScale);
		}

		/// <summary>Self-test: where a hand that holds something that stays where it is is drawn.</summary>
		internal static Vector3? FixedAt(int hand) => fixedHold[hand] ? fixedP[hand] : (Vector3?)null;

		/// <summary>This hand has the radio.</summary>
		internal static void OnRadio(int hand, bool on) => Holding(hand, RadioHolds[hand], on);

		/// <summary>The drawn hold goes over into the one the hand has now, as fast as its fingers move.</summary>
		private static void EaseHold(int h, double k)
		{
			HandHold to = holding[h], drawn = drawnHold[h];
			if (to == null) return;
			if (held[h] < 0.05) k = 1.0;
			for (int f = 0; f < 4; f++) for (int c = 0; c < 3; c++) drawn.Fingers[f][c] += (to.Fingers[f][c] - drawn.Fingers[f][c]) * k;
			for (int i = 0; i < 4; i++) drawn.Thumb[i] += (to.Thumb[i] - drawn.Thumb[i]) * k;
		}

		/// <summary>A point in a right hand's grip frame at real size, in the world, for a hand at this grip pose (the left hand: the
		/// mirror image).</summary>
		internal static Vector3 InGrip(int hand, Vector3 at, Vector3 p, Vector3 gx, Vector3 gy, Vector3 gz, double scale) =>
			p + (gx * (hand == 0 ? -at.X : at.X) + gy * at.Y + gz * at.Z) * scale;

		/// <summary>The grip axes of a hand for which two directions of its own, square to each other (l1, l2), lie along these two in
		/// the world.</summary>
		internal static void AxesFrom(Vector3 l1, Vector3 l2, Vector3 w1, Vector3 w2, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			// (as GripForKeyPinch: the world is left-handed and the hand's own space isn't, so the third goes the other way round)
			Vector3 l3 = Vector3.Cross(l1, l2), w3 = Vector3.Cross(w2, w1);
			gx = w1 * l1.X + w2 * l2.X + w3 * l3.X;
			gy = w1 * l1.Y + w2 * l2.Y + w3 * l3.Y;
			gz = w1 * l1.Z + w2 * l2.Z + w3 * l3.Z;
		}

		/// <summary>A pose part of the way (0 to 1) from one to another: straight across, and turned the short way round.</summary>
		internal static void Between(Vector3 p0, Vector3 x0, Vector3 y0, Vector3 z0, Vector3 p1, Vector3 x1, Vector3 y1, Vector3 z1, double t, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z)
		{
			p = p0 + (p1 - p0) * t;
			// the turn that takes the first one's axes to the second's: its angle from the trace, its axis from the cross products
			double angle = Math.Acos(Math.Max(-1.0, Math.Min(1.0, 0.5 * (Vector3.Dot(x0, x1) + Vector3.Dot(y0, y1) + Vector3.Dot(z0, z1) - 1.0)))) * t;
			Vector3 axis = Vector3.Cross(x0, x1) + Vector3.Cross(y0, y1) + Vector3.Cross(z0, z1);
			if (axis.NormSquared() < 1e-10)
			{
				if (Vector3.Dot(x0, x1) + Vector3.Dot(y0, y1) + Vector3.Dot(z0, z1) > 0.0) { x = x1; y = y1; z = z1; return; }
				Vector3 a = x0 + x1, b = y0 + y1, c = z0 + z1; // half a turn: the axis is what stays where it was
				axis = a.NormSquared() > b.NormSquared() ? a : b;
				if (c.NormSquared() > axis.NormSquared()) axis = c;
			}
			axis = Vector3.Normalize(axis);
			double cos = Math.Cos(angle), sin = Math.Sin(angle);
			Vector3 Turn(Vector3 v) => v * cos + Vector3.Cross(axis, v) * sin + axis * (Vector3.Dot(axis, v) * (1.0 - cos));
			x = Turn(x0);
			y = Turn(y0);
			z = Turn(z0);
		}

		/// <summary>Self-test: a hand at this grip pose holding the radio, for a picture (HideForPicture puts it away).</summary>
		internal static bool ShowOnRadio(int hand, Vector3 p, Vector3 gx, Vector3 gy, Vector3 gz) => ShowHolding(hand, RadioHolds[hand], p, gx, gy, gz);

		/// <summary>Self-test: the same with anything else; without a pose, at the one it has now (a hand on a crank in its hole).</summary>
		internal static bool ShowHolding(int hand, HandHold hold, Vector3 p, Vector3 gx, Vector3 gy, Vector3 gz)
		{
			if (!EnsureModel()) return false;
			visible[hand] = true;
			PoseHand(skin[hand], 0.0, 0.0, 0.0, null, hold, 1.0);
			Place(hand, p, gx, gy, gz, 1.0);
			return true;
		}

		/// <summary>Self-test: a fist at this grip pose, as on a cab handle, for a picture.</summary>
		internal static bool ShowFist(int hand, Vector3 p, Vector3 gx, Vector3 gy, Vector3 gz)
		{
			if (!EnsureModel()) return false;
			visible[hand] = true;
			PoseHand(skin[hand], Fist[0], Fist[1], Fist[2]);
			Place(hand, p, gx, gy, gz, 1.0);
			return true;
		}

		internal static bool ShowHolding(int hand, HandHold hold) => fixedHold[hand] && holding[hand] == hold && ShowHolding(hand, hold, fixedP[hand], fixedX[hand], fixedY[hand], fixedZ[hand]);

		/// <summary>Self-test: how far the finger that talks (the right hand's index finger, the left hand's thumb) is from a point
		/// in the right-hand grip frame, along its bones (metres), in the radio hold.</summary>
		internal static double TalkFingerFrom(int hand, Vector3 point)
		{
			if (!EnsureModel()) return double.NaN;
			double[][] scratch = new double[jointCount][];
			for (int j = 0; j < jointCount; j++) scratch[j] = new double[16];
			PoseHand(scratch, 0.0, 0.0, 0.0, null, RadioHolds[hand], 1.0);
			Vector3 P(int j)
			{
				double[] m = posedSet[j] ? posed[j] : identity, b = jointPosition[j];
				return new Vector3(
					m[0] * b[0] + m[4] * b[1] + m[8] * b[2] + m[12] + ModelOffset[0],
					m[1] * b[0] + m[5] * b[1] + m[9] * b[2] + m[13] + ModelOffset[1],
					m[2] * b[0] + m[6] * b[1] + m[10] * b[2] + m[14] + ModelOffset[2]);
			}
			int[] chain = hand == 0 ? thumbChain : fingerChains[0];
			double best = double.MaxValue;
			for (int c = 1; c + 1 < chain.Length; c++)
			{
				Vector3 a = P(chain[c]), d = P(chain[c + 1]) - a;
				double along = Math.Max(0.0, Math.Min(1.0, Vector3.Dot(point - a, d) / Math.Max(1e-12, d.NormSquared())));
				best = Math.Min(best, (a + d * along - point).Norm());
			}
			return best;
		}

		private static double[] KeyThumb()
		{
			KnowKeyGrip();
			return keyThumb;
		}

		/// <summary>A hand's key pinch in the world, from its grip pose: the point, across the bow (index to thumb), and the
		/// shank's direction. The left hand is the right one mirrored.</summary>
		internal static void KeyPinchAt(int hand, Vector3 p, Vector3 gx, Vector3 gy, Vector3 gz, double scale, out Vector3 pinch, out Vector3 across, out Vector3 along)
		{
			KnowKeyGrip();
			double m = hand == 0 ? -1.0 : 1.0;
			pinch = p + scale * (gx * (m * keyHold.X) + gy * keyHold.Y + gz * keyHold.Z);
			across = gx * (m * keyAcross.X) + gy * keyAcross.Y + gz * keyAcross.Z;
			along = gx * (m * keyAlong.X) + gy * keyAlong.Y + gz * keyAlong.Z;
		}

		/// <summary>The other way: the grip pose that puts a hand's key pinch here (self-test hands, and the hand on a key in
		/// the lock).</summary>
		internal static void GripForKeyPinch(int hand, Vector3 pinch, Vector3 across, Vector3 along, double scale, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz)
		{
			KnowKeyGrip();
			double m = hand == 0 ? -1.0 : 1.0;
			// frames from (across, along): the grip's own and the world's; the grip's axes are the rotation between them
			Vector3 la = new Vector3(m * keyAcross.X, keyAcross.Y, keyAcross.Z), ll = new Vector3(m * keyAlong.X, keyAlong.Y, keyAlong.Z);
			Vector3 l2 = Vector3.Normalize(ll - la * Vector3.Dot(ll, la)), l3 = Vector3.Cross(la, l2);
			Vector3 wa = Vector3.Normalize(across), w2 = along - wa * Vector3.Dot(along, wa);
			w2 = w2.NormSquared() > 1e-12 ? Vector3.Normalize(w2) : Vector3.Cross(wa, new Vector3(0, 1, 0));
			// OpenBVE's world is left-handed and the grip's own space isn't, so the third axis goes the other way round
			// here (it didn't: a right hand on a key was drawn as a left one, DESIGN §17.44)
			Vector3 w3 = Vector3.Cross(w2, wa);
			// world = W * L^T * local: column k of the grip axes is W * (row k of L)
			gx = wa * la.X + w2 * l2.X + w3 * l3.X;
			gy = wa * la.Y + w2 * l2.Y + w3 * l3.Y;
			gz = wa * la.Z + w2 * l2.Z + w3 * l3.Z;
			p = pinch - scale * (gx * (m * keyHold.X) + gy * keyHold.Y + gz * keyHold.Z);
		}

		/// <summary>The hand is on the door key: drawn pinching it (KeyPinch) and, when `p` is given, at that grip pose instead
		/// of the controller's (a key in the lock turns the hand with it). Placed at once, for this frame too.</summary>
		internal static void OnKey(int hand, bool on, Vector3? p = null, Vector3 gx = default(Vector3), Vector3 gy = default(Vector3), Vector3 gz = default(Vector3), double scale = 1.0)
		{
			bool was = onKey[hand];
			keyPosed[hand] = on;
			onKey[hand] = on && p != null;
			if (!onKey[hand])
			{
				if (was) BackToOwn(hand);
				return;
			}
			keyP[hand] = p.Value; keyX[hand] = gx; keyY[hand] = gy; keyZ[hand] = gz;
			if (visible[hand] && placement[hand] != null && !locked[hand]) Place(hand, p.Value, gx, gy, gz, scale);
		}

		/// <summary>Self-test: shows a hand that is on the key in the lock (OnKey with a pose), pinching it, for a picture.</summary>
		internal static bool ShowHeldForPicture(int hand)
		{
			if (!onKey[hand] || !EnsureModel()) return false;
			visible[hand] = true;
			PoseHand(skin[hand], KeyPinch[0], KeyPinch[1], KeyPinch[2], KeyThumb());
			Place(hand, keyP[hand], keyX[hand], keyY[hand], keyZ[hand], 1.0);
			return true;
		}

		internal static void HideForPicture(int hand) => visible[hand] = false;

		/// <summary>The hand model's world matrix from a grip pose.</summary>
		private static void Place(int h, Vector3 p, Vector3 gx, Vector3 gy, Vector3 gz, double playerScale)
		{
			// model -> world = grip-to-world * mirror (left hand) * player scale * model offset
			double mx = h == 0 ? -playerScale : playerScale, sc = playerScale;
			double ox = ModelOffset[0], oy = ModelOffset[1], oz = ModelOffset[2];
			double[] w = placement[h];
			w[0] = gx.X * mx; w[1] = gx.Y * mx; w[2] = gx.Z * mx; w[3] = 0;
			w[4] = gy.X * sc; w[5] = gy.Y * sc; w[6] = gy.Z * sc; w[7] = 0;
			w[8] = gz.X * sc; w[9] = gz.Y * sc; w[10] = gz.Z * sc; w[11] = 0;
			w[12] = p.X + gx.X * mx * ox + gy.X * sc * oy + gz.X * sc * oz;
			w[13] = p.Y + gx.Y * mx * ox + gy.Y * sc * oy + gz.Y * sc * oz;
			w[14] = p.Z + gx.Z * mx * ox + gy.Z * sc * oy + gz.Z * sc * oz;
			w[15] = 1;
		}

		/// <summary>Moves a drawn hand by this much (world, metres) for this frame: a finger stopped at a button's bottom
		/// (VrCabButtons) instead of going through the panel. Call after Update; IndexTip reads the moved hand after it.</summary>
		internal static void Shift(int hand, Vector3 by)
		{
			if (!visible[hand] || placement[hand] == null) return;
			placement[hand][12] += by.X;
			placement[hand][13] += by.Y;
			placement[hand][14] += by.Z;
		}

		/// <summary>Self-test (no headset): the fingertip point lies on the hand model's index finger, and IndexTip carries
		/// it through a posed hand. Returns the number of failures.</summary>
		internal static int SelfTest(Action<string> log)
		{
			if (!EnsureModel())
			{
				log("FAIL hand model didn't load.");
				return 1;
			}
			int failures = 0;
			// nearest mesh vertex to the fingertip point (bind pose)
			double nearest = double.MaxValue;
			float[] v = model.Positions;
			for (int i = 0; i < v.Length; i += 3)
			{
				double dx = v[i] - tipMesh[0], dy = v[i + 1] - tipMesh[1], dz = v[i + 2] - tipMesh[2];
				nearest = Math.Min(nearest, Math.Sqrt(dx * dx + dy * dy + dz * dz));
			}
			bool onFinger = nearest < 0.012;
			if (!onFinger) failures++;
			log((onFinger ? "ok   " : "FAIL ") + "fingertip point is " + (nearest * 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " mm from the hand's surface.");
			// the door key's pinch: thumb pad and index side about a finger's thickness either side of the 3.5 mm bow
			KnowKeyGrip();
			bool pinchOk = KeyPinchGap > 0.012 && KeyPinchGap < 0.026 && KeyPinchMiss < 0.005;
			if (!pinchOk) failures++;
			log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
				"{0}key pinch: thumb pad and index side {1:0.0} mm apart (joint centres; thumb {11:0.0} mm from where it's wanted; thumb angles {12}), at {2:0.000},{3:0.000},{4:0.000} in the grip; across {5:0.00},{6:0.00},{7:0.00}, shank {8:0.00},{9:0.00},{10:0.00}.",
				pinchOk ? "ok   " : "FAIL ", KeyPinchGap * 1000, keyHold.X, keyHold.Y, keyHold.Z, keyAcross.X, keyAcross.Y, keyAcross.Z, keyAlong.X, keyAlong.Y, keyAlong.Z, KeyPinchMiss * 1000,
				keyThumb == null ? "-" : string.Join(" ", Array.ConvertAll(keyThumb, x => x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))));
			// a hand on a key must be that hand, not its mirror image: its axes have the handedness of a real grip's
			// (x right, y up, z back is side, up, -direction in OpenBVE's world: a determinant of -1)
			for (int h = 0; h < 2; h++)
			{
				GripForKeyPinch(h, new Vector3(1, 2, 3), new Vector3(0.2, 1.0, 0.1), new Vector3(1.0, -0.1, 0.6), 1.0, out Vector3 gp, out Vector3 gx, out Vector3 gy, out Vector3 gz);
				double det = Vector3.Dot(Vector3.Cross(gx, gy), gz);
				KeyPinchAt(h, gp, gx, gy, gz, 1.0, out Vector3 back, out _, out _);
				bool handOk = Math.Abs(det + 1.0) < 1e-6 && (back - new Vector3(1, 2, 3)).Norm() < 1e-9;
				if (!handOk) failures++;
				log((handOk ? "ok   " : "FAIL ") + "a " + (h == 0 ? "left" : "right") + " hand on a key is drawn as " + (det < 0.0 ? "itself" : "the other hand (mirrored)") + ".");
			}
			// the fingertip used when the hand model is missing is where the model has it
			for (int h = 0; h < 2; h++)
			{
				double curl = curlIndex[h];
				bool shown = visible[h];
				double[] at = (double[])placement[h].Clone();
				visible[h] = true;
				curlIndex[h] = 0.0;
				PoseHand(skin[h], 0.0, 0.1, 0.0);
				Place(h, Vector3.Zero, new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1), 1.0);
				IndexTip(h, out Vector3 modelled, out _);
				Vector3 plain = BareTipForTest(h, new VrHandState { PoseValid = true, Qw = 1.0 }, (double px, double py, double pz, double qx, double qy, double qz, double qw, out Vector3 p, out Vector3 x, out Vector3 y, out Vector3 z) =>
				{
					p = new Vector3(px, py, pz);
					x = new Vector3(1, 0, 0);
					y = new Vector3(0, 1, 0);
					z = new Vector3(0, 0, 1);
				}, 1.0);
				visible[h] = shown;
				curlIndex[h] = curl;
				Array.Copy(at, placement[h], 16);
				double apart = (modelled - plain).Norm();
				if (apart > 0.006) failures++;
				log((apart <= 0.006 ? "ok   " : "FAIL ") + "without the hand model the " + (h == 0 ? "left" : "right") + " fingertip is " + (apart * 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " mm from where the model has it.");
			}
			// let go of a crank or the key in its lock, a hand is at its controller again in that same frame (it was drawn once more where
			// that had been, and a moving train had left the place behind)
			for (int h = 0; h < 2; h++)
			{
				bool shown = visible[h];
				double[] at = (double[])placement[h].Clone();
				Vector3 x = new Vector3(1, 0, 0), y = new Vector3(0, 1, 0), z = new Vector3(0, 0, -1), here = new Vector3(5.0, 0.0, 0.0);
				visible[h] = true;
				ownP[h] = here; ownX[h] = x; ownY[h] = y; ownZ[h] = z;
				string far = "";
				for (int k = 0; k < 2; k++)
				{
					Place(h, here, x, y, z, ownScale);
					IndexTip(h, out Vector3 own, out _);
					if (k == 0) Holding(h, CrankHold, true, Vector3.Zero, x, y, z, ownScale);
					else OnKey(h, true, Vector3.Zero, x, y, z, ownScale);
					IndexTip(h, out Vector3 on, out _);
					if (k == 0) Holding(h, CrankHold, false);
					else OnKey(h, false);
					IndexTip(h, out Vector3 off, out _);
					if (Math.Abs((on - own).Norm() - 5.0) > 1e-6 || (off - own).Norm() > 1e-6) far = (k == 0 ? "a crank" : "the key") + ", " + (off - own).Norm().ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " m away";
				}
				visible[h] = shown;
				Array.Copy(at, placement[h], 16);
				if (far.Length > 0) failures++;
				log((far.Length == 0 ? "ok   " : "FAIL ") + "the " + (h == 0 ? "left" : "right") + " hand is back at its controller in the frame it lets go" + (far.Length > 0 ? " (not of " + far + ")" : "") + ".");
			}
			// through IndexTip: a pointing right hand placed at the origin, unscaled
			bool wasVisible = visible[1];
			double[] wasPlacement = (double[])placement[1].Clone();
			double wasCurl = curlIndex[1];
			try
			{
				visible[1] = true;
				Array.Copy(Mat4.Identity(), placement[1], 16);
				curlIndex[1] = 0.0;
				PoseHand(skin[1], 0.0, 0.1, 0.0);
				IndexTip(1, out Vector3 tip, out bool pointing);
				double[] b = jointPosition[fingerChains[0][4]];
				double moved = Math.Sqrt(Math.Pow(tip.X - b[0], 2) + Math.Pow(tip.Y - b[1], 2) + Math.Pow(tip.Z - b[2], 2));
				bool ok = pointing && moved < 0.03;
				if (!ok) failures++;
				log((ok ? "ok   " : "FAIL ") + "pointing hand's fingertip is " + (moved * 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " mm from the model's (open finger bend only)" + (pointing ? "" : ", but not pointing") + ".");
			}
			finally
			{
				visible[1] = wasVisible;
				Array.Copy(wasPlacement, placement[1], 16);
				curlIndex[1] = wasCurl;
			}
			return failures;
		}

		/// <summary>The index fingertip in the world, as drawn this frame. False if that hand isn't shown.</summary>
		/// <param name="pointing">True while the index finger is out straight (off the trigger) and the hand is free.</param>
		internal static bool IndexTip(int hand, out Vector3 tip, out bool pointing)
		{
			tip = Vector3.Zero;
			pointing = false;
			if (bare[hand])
			{
				tip = bareTip[hand];
				pointing = barePointing[hand] && !locked[hand] && holding[hand] == null;
				return true;
			}
			if (!visible[hand] || fingerChains == null)
			{
				return false;
			}
			int j = fingerChains[0][4];
			double[] b = tipMesh, k = skin[hand][j], w = placement[hand];
			// bind position -> posed (model) -> world; both matrices are column-major
			double x = k[0] * b[0] + k[4] * b[1] + k[8] * b[2] + k[12];
			double y = k[1] * b[0] + k[5] * b[1] + k[9] * b[2] + k[13];
			double z = k[2] * b[0] + k[6] * b[1] + k[10] * b[2] + k[14];
			tip = new Vector3(w[0] * x + w[4] * y + w[8] * z + w[12], w[1] * x + w[5] * y + w[9] * z + w[13], w[2] * x + w[6] * y + w[10] * z + w[14]);
			pointing = !locked[hand] && holding[hand] == null && curlIndex[hand] < 0.35;
			return true;
		}

		/// <summary>Poses both hands for this frame.</summary>
		/// <param name="input">The controllers.</param>
		/// <param name="dt">Seconds since the last frame.</param>
		/// <param name="gripToWorld">Maps a grip pose (play space) to a world position and axes.</param>
		/// <param name="up">The cab's up direction, for the light.</param>
		/// <param name="forward">The cab's forward direction, for the light.</param>
		/// <param name="playerScale">Player size: 1 = real size; smaller makes the world look bigger.</param>
		internal static void Update(VrInput input, double dt, GripToWorld gripToWorld, Vector3 up, Vector3 forward, double playerScale)
		{
			visible[0] = visible[1] = bare[0] = bare[1] = false;
			if (!EnsureModel())
			{
				for (int h = 0; h < 2; h++) Bare(h, input != null && input.Ready ? input.Hand(h) : default(VrHandState), gripToWorld, playerScale);
				return;
			}
			lightDirection = Vector3.Normalize(up * 0.85 - forward * 0.35 + Vector3.Cross(up, forward) * 0.25);
			double k = 1.0 - Math.Exp(-Math.Max(0.0, Math.Min(dt, 0.1)) / 0.035);
			ownScale = playerScale;
			for (int h = 0; h < 2; h++)
			{
				VrHandState s = input != null && input.Ready ? input.Hand(h) : default(VrHandState);
				if (!s.PoseValid)
				{
					continue;
				}
				visible[h] = true;
				gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out ownP[h], out ownX[h], out ownY[h], out ownZ[h]);
				// Grip closes the lower three fingers, the trigger curls the index, a finger off the trigger points,
				// and the thumb lies on the controller face while it touches it (thumbs up when it doesn't).
				double index = s.TriggerTouch ? 0.30 + 0.70 * s.Trigger : 0.0;
				double fingers = 0.10 + 0.90 * s.Grip;
				double thumb = s.ThumbTouch ? 1.0 : 0.0;
				if (locked[h])
				{
					// On a cab handle: the whole hand wraps round it (or pinches a key).
					index = lockPose[h][0];
					fingers = lockPose[h][1];
					thumb = lockPose[h][2];
				}
				else if (keyPosed[h])
				{
					// On the door key (VrKey): pinching it.
					index = KeyPinch[0];
					fingers = KeyPinch[1];
					thumb = KeyPinch[2];
				}
				curlIndex[h] += (index - curlIndex[h]) * k;
				curlFingers[h] += (fingers - curlFingers[h]) * k;
				thumbRest[h] += (thumb - thumbRest[h]) * k;
				// the door key, or a reverser key on a cab handle (VrCabHandle), takes the key pinch's thumb
				EaseHold(h, k);
				held[h] += ((holding[h] != null && !locked[h] ? 1.0 : 0.0) - held[h]) * k;
				PoseHand(skin[h], curlIndex[h], curlFingers[h], thumbRest[h], keyPosed[h] && !locked[h] || locked[h] && lockPose[h] == KeyPinch ? KeyThumb() : null, drawnHold[h], held[h]);

				Vector3 p, gx, gy, gz;
				if (locked[h])
				{
					p = lockP[h]; gx = lockX[h]; gy = lockY[h]; gz = lockZ[h];
				}
				else if (onKey[h])
				{
					p = keyP[h]; gx = keyX[h]; gy = keyY[h]; gz = keyZ[h];
				}
				else if (fixedHold[h])
				{
					p = fixedP[h]; gx = fixedX[h]; gy = fixedY[h]; gz = fixedZ[h]; // (as it was: what it holds puts it right in a moment)
				}
				else
				{
					p = ownP[h]; gx = ownX[h]; gy = ownY[h]; gz = ownZ[h];
				}
				Place(h, p, gx, gy, gz, playerScale);
			}
		}

		/// <summary>A hand without a model: only its fingertip.</summary>
		private static void Bare(int h, VrHandState s, GripToWorld gripToWorld, double scale)
		{
			if (!s.PoseValid) return;
			gripToWorld(s.Px, s.Py, s.Pz, s.Qx, s.Qy, s.Qz, s.Qw, out Vector3 p, out Vector3 gx, out Vector3 gy, out Vector3 gz);
			bare[h] = true;
			barePointing[h] = !s.TriggerTouch;
			bareTip[h] = p + scale * (gx * (h == 0 ? -TipInGrip.X : TipInGrip.X) + gy * TipInGrip.Y + gz * TipInGrip.Z);
		}

		/// <summary>Self-test: this hand's fingertip without a hand model, from the same pose.</summary>
		internal static Vector3 BareTipForTest(int h, VrHandState s, GripToWorld gripToWorld, double scale)
		{
			Bare(h, s, gripToWorld, scale);
			bare[h] = false;
			return bareTip[h];
		}

		// Scratch matrices for posing, so a frame allocates nothing.
		private static double[][] posed, bindFix;
		private static bool[] posedSet;
		private static readonly double[] accumulated = new double[16], rotation = new double[16], product = new double[16];
		private static readonly double[] identity = Mat4.Identity();

		/// <summary>Multiplies the running chain transform by a rotation about a joint, in place.</summary>
		private static void Bend(double[] pivot, double[] axis, double angle)
		{
			Mat4.RotationAboutInto(pivot[0], pivot[1], pivot[2], axis[0], axis[1], axis[2], angle, rotation);
			Mat4.MultiplyInto(accumulated, rotation, product);
			Array.Copy(product, accumulated, 16);
		}

		private static void SetPosed(int joint)
		{
			Array.Copy(accumulated, posed[joint], 16);
			posedSet[joint] = true;
		}

		/// <summary>Joint skinning matrices (model space) for the given finger positions (0 = open, 1 = closed).</summary>
		/// <param name="thumbAngles">If given, the thumb is set by these instead (radians): its lift and its swing round the
		/// palm's normal at the base, then the bends at the next two joints (the key pinch, KnowKeyGrip).</param>
		/// <param name="hold">The hand goes this far (`held`, 0 to 1) into this hold instead (the radio, a crank).</param>
		private static void PoseHand(double[][] result, double index, double fingers, double thumb, double[] thumbAngles = null, HandHold hold = null, double held = 0.0)
		{
			if (hold == null || held < 0.005) { hold = null; held = 0.0; }
			for (int j = 0; j < jointCount; j++)
			{
				posedSet[j] = false;
			}
			for (int f = 0; f < 4; f++)
			{
				double curl = f == 0 ? index : fingers;
				int[] chain = fingerChains[f];
				Array.Copy(identity, accumulated, 16);
				for (int c = 1; c < chain.Length; c++)
				{
					if (c <= 3)
					{
						double bend = BendOpen[c - 1] + (BendFist[c - 1] - BendOpen[c - 1]) * curl;
						if (hold != null) bend += (hold.Fingers[f][c - 1] - bend) * held;
						Bend(jointPosition[chain[c]], fingerBendAxis[f], bend);
					}
					SetPosed(chain[c]);
				}
			}
			Array.Copy(identity, accumulated, 16);
			if (hold != null)
			{
				double[] from = thumbAngles ?? new[] { ThumbLift * (1.0 - thumb), 0.0, 0.15 * thumb, 0.35 * thumb }, to = new double[4];
				for (int i = 0; i < 4; i++) to[i] = from[i] + (hold.Thumb[i] - from[i]) * held;
				thumbAngles = to;
			}
			if (thumbAngles != null)
			{
				Bend(jointPosition[thumbChain[0]], thumbLiftAxis, thumbAngles[0]);
				Bend(jointPosition[thumbChain[0]], palmAxis, thumbAngles[1]);
				SetPosed(thumbChain[0]);
				Bend(jointPosition[thumbChain[1]], thumbBendAxis, thumbAngles[2]);
				SetPosed(thumbChain[1]);
				Bend(jointPosition[thumbChain[2]], thumbBendAxis, thumbAngles[3]);
				SetPosed(thumbChain[2]);
				SetPosed(thumbChain[3]);
			}
			else
			{
				Bend(jointPosition[thumbChain[0]], thumbLiftAxis, ThumbLift * (1.0 - thumb));
				SetPosed(thumbChain[0]);
				Bend(jointPosition[thumbChain[1]], thumbBendAxis, 0.15 * thumb);
				SetPosed(thumbChain[1]);
				Bend(jointPosition[thumbChain[2]], thumbBendAxis, 0.35 * thumb);
				SetPosed(thumbChain[2]);
				SetPosed(thumbChain[3]);
			}
			for (int j = 0; j < jointCount; j++)
			{
				Mat4.MultiplyInto(posedSet[j] ? posed[j] : identity, bindFix[j], result[j]);
			}
		}

		// ---- small vector helpers on double[3] ----
		private static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
		private static double[] Scale(double[] a, double s) => new[] { a[0] * s, a[1] * s, a[2] * s };
		private static double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
		private static double[] Normalize(double[] a)
		{
			double n = Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
			return n > 0 ? Scale(a, 1.0 / n) : a;
		}

		// ---- GL ----

		private static string VertexSource => @"#version 410 core
layout(location = 0) in vec3 iPosition;
layout(location = 1) in vec3 iNormal;
layout(location = 2) in vec4 iJoints;
layout(location = 3) in vec4 iWeights;
uniform mat4 uProjection;
uniform mat4 uBones[" + jointCount + @"];
uniform mat3 uNormals[" + jointCount + @"];
out vec3 vNormal;
void main()
{
	ivec4 j = ivec4(iJoints + 0.5);
	vec4 w = iWeights / max(iWeights.x + iWeights.y + iWeights.z + iWeights.w, 1e-6);
	mat4 m = uBones[j.x] * w.x + uBones[j.y] * w.y + uBones[j.z] * w.z + uBones[j.w] * w.w;
	mat3 n = uNormals[j.x] * w.x + uNormals[j.y] * w.y + uNormals[j.z] * w.z + uNormals[j.w] * w.w;
	vNormal = n * iNormal;
	gl_Position = uProjection * m * vec4(iPosition, 1.0);
}";

		private const string FragmentSource = @"#version 410 core
in vec3 vNormal;
uniform vec3 uLight;
uniform vec3 uColour;
uniform float uAmbient;
layout(location = 0) out vec4 fragColor;
void main()
{
	vec3 n = normalize(vNormal);
	float l = dot(n, uLight);
	float diffuse = mix(max(l, 0.0), 0.5 * (l + 1.0), 0.6);
	fragColor = vec4(uColour * (uAmbient + (1.0 - uAmbient) * diffuse), 1.0);
}";

		private static int Compile(ShaderType type, string source)
		{
			int shader = GL.CreateShader(type);
			GL.ShaderSource(shader, source);
			GL.CompileShader(shader);
			GL.GetShader(shader, ShaderParameter.CompileStatus, out int ok);
			if (ok == 0)
			{
				string info = GL.GetShaderInfoLog(shader);
				GL.DeleteShader(shader);
				throw new InvalidOperationException(type + ": " + info);
			}
			return shader;
		}

		private static bool EnsureGl()
		{
			if (program != 0)
			{
				return true;
			}
			if (glFailed || model == null)
			{
				return false;
			}
			int previousVao = GL.GetInteger(GetPName.VertexArrayBinding);
			try
			{
				int vs = Compile(ShaderType.VertexShader, VertexSource);
				int fs = Compile(ShaderType.FragmentShader, FragmentSource);
				int p = GL.CreateProgram();
				GL.AttachShader(p, vs);
				GL.AttachShader(p, fs);
				GL.LinkProgram(p);
				GL.DeleteShader(vs);
				GL.DeleteShader(fs);
				GL.GetProgram(p, GetProgramParameterName.LinkStatus, out int linked);
				if (linked == 0)
				{
					string info = GL.GetProgramInfoLog(p);
					GL.DeleteProgram(p);
					throw new InvalidOperationException("link: " + info);
				}
				uProjection = GL.GetUniformLocation(p, "uProjection");
				uBones = GL.GetUniformLocation(p, "uBones");
				uNormals = GL.GetUniformLocation(p, "uNormals");
				uLight = GL.GetUniformLocation(p, "uLight");
				uColour = GL.GetUniformLocation(p, "uColour");
				uAmbient = GL.GetUniformLocation(p, "uAmbient");

				int n = model.VertexCount;
				float[] vertices = new float[n * 14];
				for (int i = 0; i < n; i++)
				{
					int o = i * 14;
					Array.Copy(model.Positions, i * 3, vertices, o, 3);
					Array.Copy(model.Normals, i * 3, vertices, o + 3, 3);
					Array.Copy(model.Joints, i * 4, vertices, o + 6, 4);
					Array.Copy(model.Weights, i * 4, vertices, o + 10, 4);
				}
				indexCount = model.Indices.Length;

				vao = GL.GenVertexArray();
				GL.BindVertexArray(vao);
				vbo = GL.GenBuffer();
				GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
				GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);
				ebo = GL.GenBuffer();
				GL.BindBuffer(BufferTarget.ElementArrayBuffer, ebo);
				GL.BufferData(BufferTarget.ElementArrayBuffer, indexCount * sizeof(uint), model.Indices, BufferUsageHint.StaticDraw);
				const int stride = 14 * sizeof(float);
				GL.EnableVertexAttribArray(0);
				GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, 0);
				GL.EnableVertexAttribArray(1);
				GL.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, 3 * sizeof(float));
				GL.EnableVertexAttribArray(2);
				GL.VertexAttribPointer(2, 4, VertexAttribPointerType.Float, false, stride, 6 * sizeof(float));
				GL.EnableVertexAttribArray(3);
				GL.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, stride, 10 * sizeof(float));
				GL.BindVertexArray(previousVao);
				GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
				program = p;
				return true;
			}
			catch (Exception ex)
			{
				glFailed = true;
				GL.BindVertexArray(previousVao);
				Program.FileSystem.AppendToLogFile("VR: hands disabled after an error: " + ex.Message);
				return false;
			}
		}

		/// <summary>Draws the hands into the current eye. Called from the cab pass, after the cab's opaque faces,
		/// so the hands are hidden behind panels and seen through the cab's glass.</summary>
		internal static void Draw(NewRenderer renderer)
		{
			if (!AnyVisible || !EnsureGl())
			{
				return;
			}
			GL.UseProgram(program);
			WriteRowMajor(projectionData, renderer.CurrentProjectionMatrix);
			GL.UniformMatrix4(uProjection, 1, false, projectionData);
			GL.Uniform3(uLight, (float)lightDirection.X, (float)lightDirection.Y, (float)lightDirection.Z);
			GL.Uniform3(uColour, SkinColour[0], SkinColour[1], SkinColour[2]);
			GL.Uniform1(uAmbient, 0.42f);
			GL.Disable(EnableCap.CullFace);
			GL.Disable(EnableCap.Blend);
			GL.Enable(EnableCap.DepthTest);
			GL.DepthMask(true);
			GL.BindVertexArray(vao);

			// The view as a column-vector matrix: the row-major Matrix4D's rows, in order, are its columns.
			Matrix4D v = renderer.CurrentViewMatrix;
			double[] view = viewScratch;
			view[0] = v.Row0.X; view[1] = v.Row0.Y; view[2] = v.Row0.Z; view[3] = v.Row0.W;
			view[4] = v.Row1.X; view[5] = v.Row1.Y; view[6] = v.Row1.Z; view[7] = v.Row1.W;
			view[8] = v.Row2.X; view[9] = v.Row2.Y; view[10] = v.Row2.Z; view[11] = v.Row2.W;
			view[12] = v.Row3.X; view[13] = v.Row3.Y; view[14] = v.Row3.Z; view[15] = v.Row3.W;
			Vector3 eye = renderer.Camera.AbsolutePosition;
			for (int h = 0; h < 2; h++)
			{
				if (!visible[h])
				{
					continue;
				}
				// World relative to the eye (keeps float precision), OpenBVE's flipped z, then the view rotation.
				double[] rel = relScratch;
				Array.Copy(placement[h], rel, 16);
				rel[12] -= eye.X; rel[13] -= eye.Y; rel[14] -= eye.Z;
				for (int c = 0; c < 4; c++)
				{
					rel[c * 4 + 2] = -rel[c * 4 + 2];
				}
				double[] toView = toViewScratch;
				Mat4.MultiplyInto(view, rel, toView);
				double[] mv = mvScratch, w = worldScratch;
				for (int j = 0; j < jointCount; j++)
				{
					Mat4.MultiplyInto(toView, skin[h][j], mv);
					for (int i = 0; i < 16; i++)
					{
						boneData[j * 16 + i] = (float)mv[i];
					}
					// Normals go to the world (before the flip and view), where the light is.
					Mat4.MultiplyInto(placement[h], skin[h][j], w);
					int o = j * 9;
					normalData[o + 0] = (float)w[0]; normalData[o + 1] = (float)w[1]; normalData[o + 2] = (float)w[2];
					normalData[o + 3] = (float)w[4]; normalData[o + 4] = (float)w[5]; normalData[o + 5] = (float)w[6];
					normalData[o + 6] = (float)w[8]; normalData[o + 7] = (float)w[9]; normalData[o + 8] = (float)w[10];
				}
				GL.UniformMatrix4(uBones, jointCount, false, boneData);
				GL.UniformMatrix3(uNormals, jointCount, false, normalData);
				GL.DrawElements(PrimitiveType.Triangles, indexCount, DrawElementsType.UnsignedInt, 0);
			}

			GL.BindVertexArray(0);
			// Hand the renderer its own shader back (re-binds its program without asking GL what was bound).
			LibRender2.Shaders.AbstractShader shader = renderer.CurrentShader;
			if (shader != null)
			{
				shader.Deactivate();
				shader.Activate();
			}
		}

		private static readonly double[] viewScratch = new double[16], relScratch = new double[16], toViewScratch = new double[16], mvScratch = new double[16], worldScratch = new double[16];

		/// <summary>Writes a row-major Matrix4D so that GLSL reads it as the matching column-vector matrix.</summary>
		private static void WriteRowMajor(float[] target, Matrix4D m)
		{
			target[0] = (float)m.Row0.X; target[1] = (float)m.Row0.Y; target[2] = (float)m.Row0.Z; target[3] = (float)m.Row0.W;
			target[4] = (float)m.Row1.X; target[5] = (float)m.Row1.Y; target[6] = (float)m.Row1.Z; target[7] = (float)m.Row1.W;
			target[8] = (float)m.Row2.X; target[9] = (float)m.Row2.Y; target[10] = (float)m.Row2.Z; target[11] = (float)m.Row2.W;
			target[12] = (float)m.Row3.X; target[13] = (float)m.Row3.Y; target[14] = (float)m.Row3.Z; target[15] = (float)m.Row3.W;
		}

		/// <summary>Frees the GL objects. Call with the GL context current.</summary>
		internal static void Dispose()
		{
			if (program != 0) { GL.DeleteProgram(program); program = 0; }
			if (vao != 0) { GL.DeleteVertexArray(vao); vao = 0; }
			if (vbo != 0) { GL.DeleteBuffer(vbo); vbo = 0; }
			if (ebo != 0) { GL.DeleteBuffer(ebo); ebo = 0; }
			visible[0] = visible[1] = bare[0] = bare[1] = false;
		}
	}
}
