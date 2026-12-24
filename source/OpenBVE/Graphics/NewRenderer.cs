using LibRender2;
using LibRender2.MotionBlurs;
using LibRender2.Objects;
using LibRender2.Overlays;
using LibRender2.Screens;
using LibRender2.Shaders;
using LibRender2.Viewports;
using OpenBve.Graphics.Renderers;
using OpenBveApi;
using OpenBveApi.Colors;
using OpenBveApi.FileSystem;
using OpenBveApi.Graphics;
using OpenBveApi.Hosts;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using OpenBveApi.Routes;
using OpenBveApi.Textures;
using OpenTK.Graphics.OpenGL;
using System;
using System.Collections.Generic;
using System.Linq;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal class NewRenderer : BaseRenderer
	{
		internal bool OptionClock = false;
		internal GradientDisplayMode OptionGradient = GradientDisplayMode.None;
		internal SpeedDisplayMode OptionSpeed = SpeedDisplayMode.None;
		internal DistanceToNextStationDisplayMode OptionDistanceToNextStation = DistanceToNextStationDisplayMode.None;
		internal bool OptionFrameRates = false;
		internal bool OptionBrakeSystems = false;
		internal bool DebugTouchMode = false;

		internal Shader pickingShader;
		private Events events;
		private Overlays overlays;
		internal Touch Touch;

		public override void Initialize()
		{
			base.Initialize();
			if (pickingShader == null)
			{
				pickingShader = new Shader(this, "default", "picking", true);
			}

			pickingShader.Activate();
			pickingShader.Deactivate();

            events = new Events(this);
			overlays = new Overlays(this);
			Touch = new Touch(this);
			ObjectsSortedByStart = new int[] { };
			ObjectsSortedByEnd = new int[] { };
			
			
			Program.FileSystem.AppendToLogFile("Renderer initialised successfully.");
		}
		
		/// <summary>True while one VR eye is being drawn. Screen.Width and Height are then the eye's size.</summary>
		internal bool VrEyeActive;
		/// <summary>OpenBVE VR: the cab and the train are one space (D17): the cab pass keeps the scenery's depth instead of
		/// clearing it, and both passes share one projection. Set per eye while in the cab view.</summary>
		internal bool VrOneSpace;
		/// <summary>The VR eye's field of view, as tangents of its edge angles (left and down are negative).</summary>
		internal double VrTanLeft, VrTanRight, VrTanUp, VrTanDown;
		/// <summary>Frame-time lines shown in the headset and on the desktop mirror; null to hide.</summary>
		internal string[] VrStatsLines;
		/// <summary>A message to the player, for a few seconds (VrNotice), or null.</summary>
		internal string VrNoticeText;
		/// <summary>True for the second VR eye: reuse the face lists built for the first eye instead of copying and sorting again.</summary>
		internal bool VrReuseFaceLists;
		private List<FaceState> vrOpaqueFaces, vrAlphaFaces, vrOverlayOpaqueFaces, vrOverlayAlphaFaces;
		/// <summary>OpenBVE VR: the view both eyes see together, as tangents from the first eye (set each frame by the VR
		/// renderer; unset, the eye's own). What lies wholly outside it isn't drawn.</summary>
		internal double VrCullLeft, VrCullRight, VrCullUp, VrCullDown;
		/// <summary>OpenBVE VR: objects wholly farther than this (metres) aren't drawn in the headset (0: as far as the game's
		/// viewing distance). Down an El, hundreds of tie and trestle blocks 300-600 m off are each a draw call per eye, and
		/// show as a few pixels (DESIGN §17.21). vr.cfg farScenery=.</summary>
		internal double VrFar = 350.0;
		internal bool VrCullSet;
		/// <summary>For measuring: draw everything, as before view culling.</summary>
		internal bool VrNoCull;
		/// <summary>How many faces the last VR frame left out as outside the view, and kept.</summary>
		internal int VrCulledFaces, VrKeptFaces;
		private readonly System.Runtime.CompilerServices.ConditionalWeakTable<OpenBveApi.Objects.Mesh, double[]> vrSpheres = new System.Runtime.CompilerServices.ConditionalWeakTable<OpenBveApi.Objects.Mesh, double[]>();
		private readonly Dictionary<ObjectState, bool> vrInView = new Dictionary<ObjectState, bool>();

		/// <summary>A mesh's bounding sphere in its own coordinates: centre x, y, z and radius.</summary>
		private double[] VrSphere(OpenBveApi.Objects.Mesh mesh)
		{
			if (vrSpheres.TryGetValue(mesh, out double[] s) && s[4] == mesh.Vertices.Length) return s;
			Vector3 lo = new Vector3(double.MaxValue, double.MaxValue, double.MaxValue), hi = -lo;
			foreach (VertexTemplate v in mesh.Vertices)
			{
				lo = new Vector3(Math.Min(lo.X, v.Coordinates.X), Math.Min(lo.Y, v.Coordinates.Y), Math.Min(lo.Z, v.Coordinates.Z));
				hi = new Vector3(Math.Max(hi.X, v.Coordinates.X), Math.Max(hi.Y, v.Coordinates.Y), Math.Max(hi.Z, v.Coordinates.Z));
			}
			s = mesh.Vertices.Length == 0 ? new double[] { 0, 0, 0, 0, 0 } : new[] { 0.5 * (lo.X + hi.X), 0.5 * (lo.Y + hi.Y), 0.5 * (lo.Z + hi.Z), 0.5 * (hi - lo).Norm(), mesh.Vertices.Length };
			vrSpheres.Remove(mesh);
			vrSpheres.Add(mesh, s);
			return s;
		}

		/// <summary>Whether any of the object can be in the view (its bounding sphere against the view's four sides).</summary>
		private bool VrInView(ObjectState state)
		{
			if (state?.Prototype?.Mesh?.Vertices == null) return true;
			if (vrInView.TryGetValue(state, out bool known)) return known;
			double[] s = VrSphere(state.Prototype.Mesh);
			Matrix4D m = state.ModelMatrix;
			// model -> world (OpenBVE's matrices work on z-flipped coordinates), relative to the eye
			double x = s[0], y = s[1], z = -s[2];
			Vector3 c = new Vector3(
				x * m.Row0.X + y * m.Row1.X + z * m.Row2.X + m.Row3.X,
				x * m.Row0.Y + y * m.Row1.Y + z * m.Row2.Y + m.Row3.Y,
				-(x * m.Row0.Z + y * m.Row1.Z + z * m.Row2.Z + m.Row3.Z)) - Camera.AbsolutePosition;
			double scale = Math.Max(new Vector3(m.Row0.X, m.Row0.Y, m.Row0.Z).Norm(), Math.Max(new Vector3(m.Row1.X, m.Row1.Y, m.Row1.Z).Norm(), new Vector3(m.Row2.X, m.Row2.Y, m.Row2.Z).Norm()));
			double r = s[3] * scale + 0.1; // + the other eye and head movement before the next frame
			if (VrFar > 0.0 && c.Norm() - r > VrFar)
			{
				vrInView[state] = false;
				return false;
			}
			double cx = Vector3.Dot(c, Camera.AbsoluteSide), cy = Vector3.Dot(c, Camera.AbsoluteUp), cz = Vector3.Dot(c, Camera.AbsoluteDirection);
			bool In(double along, double tan) => along - cz * tan <= r * Math.Sqrt(1 + tan * tan);
			bool inView = cz > -r
				&& In(cx, VrCullRight) && In(-cx, -VrCullLeft)
				&& In(cy, VrCullUp) && In(-cy, -VrCullDown);
			vrInView[state] = inView;
			return inView;
		}

		/// <summary>Self-test: the faces the last VR eye drew (after leaving out what's outside the view).</summary>
		internal IEnumerable<FaceState> VrDrawnFaces()
		{
			foreach (var l in new[] { vrOpaqueFaces, vrAlphaFaces, vrOverlayOpaqueFaces, vrOverlayAlphaFaces })
			{
				if (l == null) continue;
				foreach (FaceState f in l) yield return f;
			}
			if (VrTexArray.Active)
			{
				foreach (FaceState f in VrTexArray.TakenFaces) yield return f;
			}
		}

		/// <summary>The faces whose objects can be in the view, in the same order.</summary>
		private List<FaceState> VrCull(IList<FaceState> faces, List<FaceState> kept)
		{
			kept.Clear();
			foreach (FaceState f in faces)
			{
				if (VrInView(f.Object)) kept.Add(f);
			}
			VrCulledFaces += faces.Count - kept.Count;
			VrKeptFaces += kept.Count;
			return kept;
		}

		/// <summary>Self-test: the parts that are drawn once though their picture is a see-through one (VrSoftMap) go back among the
		/// see-through ones, as OpenBVE has them.</summary>
		internal bool VrTwice;

		/// <summary>For measuring (the stress test): what the last VR frame's steps took on the processor, ms, both eyes.</summary>
		internal readonly double[] VrSteps = new double[VrStepNames.Length];
		internal static readonly string[] VrStepNames = { "sky and light", "what's in view", "sorting", "faster path's lists", "solid faces", "faster path", "see-through faces", "cab and hands", "other" };
		private long vrStepFrom;
		private void VrStep(int step)
		{
			if (!VrEyeActive) return;
			long t = System.Diagnostics.Stopwatch.GetTimestamp();
			VrSteps[step] += (t - vrStepFrom) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			vrStepFrom = t;
		}

		// (kept from frame to frame: the four lists were 17 to 60 kB of garbage a frame)
		private readonly List<FaceState>[] vrCullLists = { new List<FaceState>(), new List<FaceState>(), new List<FaceState>(), new List<FaceState>() };

		protected override void UpdateViewport(int width, int height)
		{
			Screen.Width = width;
			Screen.Height = height;
			GL.Viewport(0, 0, Screen.Width, Screen.Height);

			double nearClip, farClip;
			switch (CurrentViewportMode)
			{
				case ViewportMode.Cab:
					nearClip = Math.Max(0.01, Interface.CurrentOptions.NearClipCab);
					farClip = 50.0;
					break;
				default:
					nearClip = Math.Max(0.01, Interface.CurrentOptions.NearClipScenery);
					farClip = Program.CurrentRoute.CurrentBackground is BackgroundObject b ? Math.Max(Program.CurrentRoute.CurrentBackground.BackgroundImageDistance, b.ClipDistance) : Program.CurrentRoute.CurrentBackground.BackgroundImageDistance;
					break;
			}

			if (VrEyeActive)
			{
				if (VrOneSpace)
				{
					// Cab and train in one space: the cab pass keeps the scenery's depth, so both passes use the cab's
					// near plane and the scenery's far plane.
					nearClip = Math.Max(0.01, Interface.CurrentOptions.NearClipCab);
					farClip = Program.CurrentRoute.CurrentBackground is BackgroundObject bo ? Math.Max(Program.CurrentRoute.CurrentBackground.BackgroundImageDistance, bo.ClipDistance) : Program.CurrentRoute.CurrentBackground.BackgroundImageDistance;
				}
				// The headset's eyes are off-centre, so build the frustum from the four edge angles.
				Screen.AspectRatio = (VrTanRight - VrTanLeft) / (VrTanUp - VrTanDown);
				Camera.HorizontalViewingAngle = Math.Atan(VrTanRight) - Math.Atan(VrTanLeft);
				CurrentProjectionMatrix = Matrix4D.CreatePerspectiveOffCenter(VrTanLeft * nearClip, VrTanRight * nearClip, VrTanDown * nearClip, VrTanUp * nearClip, nearClip, farClip);
				if (ReversedDepth)
				{
					// clip z' = (w - z) / 2: the near plane goes to depth 1 and the far plane to 0 (clip control 0..1).
					CurrentProjectionMatrix.Row0.Z = 0.5 * (CurrentProjectionMatrix.Row0.W - CurrentProjectionMatrix.Row0.Z);
					CurrentProjectionMatrix.Row1.Z = 0.5 * (CurrentProjectionMatrix.Row1.W - CurrentProjectionMatrix.Row1.Z);
					CurrentProjectionMatrix.Row2.Z = 0.5 * (CurrentProjectionMatrix.Row2.W - CurrentProjectionMatrix.Row2.Z);
					CurrentProjectionMatrix.Row3.Z = 0.5 * (CurrentProjectionMatrix.Row3.W - CurrentProjectionMatrix.Row3.Z);
				}
				// The touch-picking buffer follows the mouse and the window, not the eyes.
				return;
			}

			Screen.AspectRatio = Screen.Width / (double)Screen.Height;
			Camera.HorizontalViewingAngle = 2.0 * Math.Atan(Math.Tan(0.5 * Camera.VerticalViewingAngle) * Screen.AspectRatio);
			CurrentProjectionMatrix = Matrix4D.CreatePerspectiveFieldOfView(Camera.VerticalViewingAngle, Screen.AspectRatio, nearClip, farClip);

			Touch.UpdateViewport();
		}

		/// <summary>OpenBVE VR: straight ahead of the head in the current eye's own frame (the tangent to the right of its axis).</summary>
		internal double VrStatsAhead;

		/// <summary>Where straight ahead is across an eye's picture (pixels): not its middle, an eye sees further to its
		/// own side; and text at a different place for each eye is seen double.</summary>
		internal static double VrStatsX(double width, double tanLeft, double tanRight, double ahead) => width * (ahead - tanLeft) / (tanRight - tanLeft);

		/// <summary>Draws the frame-time lines near the middle of the current screen or eye.</summary>
		private void DrawVrStats()
		{
			bool stats = VrStatsLines != null && VrStatsLines.Length > 0;
			if (!stats && VrNoticeText == null)
			{
				return;
			}
			ResetOpenGlState();
			UnsetAlphaFunc();
			SetBlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
			GL.Disable(EnableCap.DepthTest);
			PushMatrix(MatrixMode.Projection);
			Matrix4D.CreateOrthographicOffCenter(0.0f, Screen.Width, Screen.Height, 0.0f, -1.0f, 1.0f, out CurrentProjectionMatrix);
			PushMatrix(MatrixMode.Modelview);
			CurrentViewMatrix = Matrix4D.Identity;
			double lineHeight = Fonts.NormalFont.FontSize * 1.4;
			double y = Screen.Height * (VrEyeActive ? 0.64 : 0.04);
			double x = VrEyeActive ? VrStatsX(Screen.Width, VrTanLeft, VrTanRight, VrStatsAhead) : Screen.Width * 0.5;
			if (VrNoticeText != null)
			{
				// a message, bigger, above the middle's lower edge: where a subtitle would be
				string[] lines = VrNoticeText.Split('\n');
				LibRender2.Text.OpenGlFont font = VrEyeActive ? Fonts.EvenLargerFont : Fonts.LargeFont;
				double high = font.FontSize * 1.35, top = VrEyeActive ? Screen.Height * 0.62 - lines.Length * high : Screen.Height * 0.12;
				for (int i = 0; i < lines.Length; i++)
				{
					OpenGlString.Draw(font, lines[i], new Vector2(x, top + i * high), TextAlignment.TopMiddle, Color128.White, true);
				}
			}
			for (int i = 0; stats && i < VrStatsLines.Length; i++)
			{
				OpenGlString.Draw(Fonts.NormalFont, VrStatsLines[i], new Vector2(x, y + i * lineHeight), TextAlignment.TopMiddle, Color128.White, true);
			}
			PopMatrix(MatrixMode.Modelview);
			PopMatrix(MatrixMode.Projection);
		}

		/// <summary>Draws the normal HUD and the VR frame-time lines on the desktop window, after a VR eye has been copied into it.</summary>
		internal void RenderDesktopOverlays(double realTimeElapsed)
		{
			ResetOpenGlState();
			UnsetAlphaFunc();
			SetBlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
			GL.Disable(EnableCap.DepthTest);
			overlays.Render(realTimeElapsed);
			DrawVrStats();
			OptionLighting = true;
		}
		
		internal void RenderScene(double TimeElapsed, double RealTimeElapsed)
		{
			if (VrEyeActive)
			{
				if (!VrReuseFaceLists) Array.Clear(VrSteps, 0, VrSteps.Length);
				vrStepFrom = System.Diagnostics.Stopwatch.GetTimestamp();
			}
			ReleaseResources();
			// initialize
			ResetOpenGlState();

			if (OptionWireFrame)
			{
				if (Program.CurrentRoute.CurrentFog.Start < Program.CurrentRoute.CurrentFog.End)
				{
					const float fogDistance = 600.0f;
					float n = (fogDistance - Program.CurrentRoute.CurrentFog.Start) / (Program.CurrentRoute.CurrentFog.End - Program.CurrentRoute.CurrentFog.Start);
					float cr = n * inv255 * Program.CurrentRoute.CurrentFog.Color.R;
					float cg = n * inv255 * Program.CurrentRoute.CurrentFog.Color.G;
					float cb = n * inv255 * Program.CurrentRoute.CurrentFog.Color.B;
					GL.ClearColor(cr, cg, cb, 1.0f);
				}
				else
				{
					GL.ClearColor(0.0f, 0.0f, 0.0f, 1.0f);
				}
			}
			else
			{
				GL.ClearColor(Interface.CurrentOptions.ClearColor.R * inv255, Interface.CurrentOptions.ClearColor.G * inv255, Interface.CurrentOptions.ClearColor.B * inv255, 1.0f);
			}

			GL.ClearDepth(ReversedDepth ? 0.0 : 1.0);
			GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
			GL.ClearDepth(1.0);
			
			// set up camera and lighting early for shadows
			CurrentViewMatrix = Matrix4D.LookAt(Vector3.Zero, new Vector3(Camera.AbsoluteDirection.X, Camera.AbsoluteDirection.Y, -Camera.AbsoluteDirection.Z), new Vector3(Camera.AbsoluteUp.X, Camera.AbsoluteUp.Y, -Camera.AbsoluteUp.Z));
			TransformedLightPosition = new Vector3(Lighting.OptionLightPosition.X, Lighting.OptionLightPosition.Y, -Lighting.OptionLightPosition.Z);
			TransformedLightPosition.Transform(CurrentViewMatrix);

			UpdateViewport(ViewportChangeMode.ChangeToScenery);

			// OpenBVE VR: the shadow pass doesn't know the eyes' reversed depth: it cost their time and drew nothing
			if (!ReversedDepth) PerformCSMShadowPass();

            if (Lighting.ShouldInitialize)
			{
				Lighting.Initialize();
				Lighting.ShouldInitialize = false;
			}
			
			Lighting.OptionLightingResultingAmount = (Lighting.OptionAmbientColor.R + Lighting.OptionAmbientColor.G + Lighting.OptionAmbientColor.B) / 480.0f;

			if (Lighting.OptionLightingResultingAmount > 1.0f)
			{
				Lighting.OptionLightingResultingAmount = 1.0f;
			}
			// fog
			double fd = Program.CurrentRoute.NextFog.TrackPosition - Program.CurrentRoute.PreviousFog.TrackPosition;

			if (fd != 0.0)
			{
				float fr = (float)((CameraTrackFollower.TrackPosition - Program.CurrentRoute.PreviousFog.TrackPosition) / fd);
				float frc = 1.0f - fr;
				Program.CurrentRoute.CurrentFog.Start = Program.CurrentRoute.PreviousFog.Start * frc + Program.CurrentRoute.NextFog.Start * fr;
				Program.CurrentRoute.CurrentFog.End = Program.CurrentRoute.PreviousFog.End * frc + Program.CurrentRoute.NextFog.End * fr;
				Program.CurrentRoute.CurrentFog.Color.R = (byte)(Program.CurrentRoute.PreviousFog.Color.R * frc + Program.CurrentRoute.NextFog.Color.R * fr);
				Program.CurrentRoute.CurrentFog.Color.G = (byte)(Program.CurrentRoute.PreviousFog.Color.G * frc + Program.CurrentRoute.NextFog.Color.G * fr);
				Program.CurrentRoute.CurrentFog.Color.B = (byte)(Program.CurrentRoute.PreviousFog.Color.B * frc + Program.CurrentRoute.NextFog.Color.B * fr);
				if (!Program.CurrentRoute.CurrentFog.IsLinear)
				{
					Program.CurrentRoute.CurrentFog.Density = Program.CurrentRoute.PreviousFog.Density * frc + Program.CurrentRoute.NextFog.Density * fr;
				}
			}
			else
			{
				Program.CurrentRoute.CurrentFog = Program.CurrentRoute.PreviousFog;
			}

			DefaultShader.Activate();
			BindCSMToDefaultShader();

            // render background
            // n.b. must disable shadows
            GL.Disable(EnableCap.DepthTest);
			DefaultShader.SetShadowEnabled(false);
			Program.CurrentRoute.UpdateBackground(TimeElapsed, Program.Renderer.CurrentInterface != InterfaceType.Normal);
			DefaultShader.SetShadowEnabled(ShadowsEnabled && !ReversedDepth);


			// fog
			float aa = Program.CurrentRoute.CurrentFog.Start;
			float bb = Program.CurrentRoute.CurrentFog.End;

			if (aa < bb && aa < Program.CurrentRoute.CurrentBackground.BackgroundImageDistance)
			{
				Fog.Enabled = true;
				Fog.Start = aa;
				Fog.End = bb;
				Fog.Color = Program.CurrentRoute.CurrentFog.Color;
				Fog.Density = Program.CurrentRoute.CurrentFog.Density;
				Fog.IsLinear = Program.CurrentRoute.CurrentFog.IsLinear;
				Fog.Set();
			}
			else
			{
				Fog.Enabled = false;
			}

            // world layer
            // opaque face
            //Setup the shader for rendering the scene
            if (OptionLighting)
            {
	            DefaultShader.SetIsLight(true);
	            DefaultShader.SetLightPosition(TransformedLightPosition);
	            DefaultShader.SetLightAmbient(Lighting.OptionAmbientColor);
	            DefaultShader.SetLightDiffuse(Lighting.OptionDiffuseColor);
	            DefaultShader.SetLightSpecular(Lighting.OptionSpecularColor);
	            DefaultShader.SetLightModel(Lighting.LightModel);
            }
            Fog.Set();
            DefaultShader.SetTexture(0);
            DefaultShader.SetCurrentProjectionMatrix(CurrentProjectionMatrix);

            ResetOpenGlState();
			VrStep(0);
			List<FaceState> opaqueFaces, alphaFaces, overlayOpaqueFaces, overlayAlphaFaces;
			if (VrEyeActive && VrReuseFaceLists && vrOpaqueFaces != null)
			{
				// VR second eye: the eyes are 6 cm apart, so the first eye's lists and sort order are still right.
				opaqueFaces = vrOpaqueFaces;
				alphaFaces = vrAlphaFaces;
				overlayOpaqueFaces = vrOverlayOpaqueFaces;
				overlayAlphaFaces = vrOverlayAlphaFaces;
			}
			else
			{
				if (VrEyeActive)
				{
					// Only what both eyes can see (VR draws everything twice, and the lists hold what is behind you too).
					if (!VrCullSet)
					{
						VrCullLeft = VrTanLeft; VrCullRight = VrTanRight; VrCullUp = VrTanUp; VrCullDown = VrTanDown;
					}
					vrInView.Clear();
					VrCulledFaces = 0;
					VrKeptFaces = 0;
				}
				lock (VisibleObjects.LockObject)
				{
					VisibleObjects.Purge();
					if (VrEyeActive && !VrNoCull)
					{
						// (and only that is put in order)
						opaqueFaces = VrCull(VisibleObjects.OpaqueFaces, vrCullLists[0]);
						alphaFaces = VrCull(VisibleObjects.AlphaFaces, vrCullLists[1]);
						overlayOpaqueFaces = VrCull(VisibleObjects.OverlayOpaqueFaces, vrCullLists[2]);
						overlayAlphaFaces = VrCull(VisibleObjects.OverlayAlphaFaces, vrCullLists[3]);
						VrStep(1);
						if (VrTwice)
						{
							alphaFaces.AddRange(opaqueFaces.Where(f => VisibleObjects.IsCutoutFace(f.Object, f.Face)));
							opaqueFaces.RemoveAll(f => VisibleObjects.IsCutoutFace(f.Object, f.Face));
						}
						alphaFaces = VisibleObjects.GetSortedPolygons(alphaFaces);
						overlayAlphaFaces = VisibleObjects.GetSortedPolygons(overlayAlphaFaces);
						VrStep(2);
					}
					else
					{
						opaqueFaces = VisibleObjects.OpaqueFaces.ToList();
						alphaFaces = VisibleObjects.GetSortedPolygons();
						overlayOpaqueFaces = VisibleObjects.OverlayOpaqueFaces.ToList();
						overlayAlphaFaces = VisibleObjects.GetSortedPolygons(true);
						VrStep(2);
					}
				}
				if (VrEyeActive)
				{
					// OpenBVE VR: the static scenery the texture-array path draws in one call per mesh (DESIGN §17.38)
					if (VrTexArray.Active)
					{
						VrTexArray.Take(ref opaqueFaces, ref alphaFaces);
						// the cab's (DESIGN §17.40), except a flat 2D panel's: that isn't drawn in the pass where this path draws the cab
						if (Camera.CurrentRestriction == CameraRestrictionMode.NotAvailable || Camera.CurrentRestriction == CameraRestrictionMode.Restricted3D)
						{
							VrTexArray.Take(ref overlayOpaqueFaces, ref overlayAlphaFaces, true);
						}
					}
					VrCarCut.Sort(alphaFaces, TrainManager.PlayerTrain); // rain doesn't fall inside the car (DESIGN §17.44)
					vrOpaqueFaces = opaqueFaces;
					vrAlphaFaces = alphaFaces;
					vrOverlayOpaqueFaces = overlayOpaqueFaces;
					vrOverlayAlphaFaces = overlayAlphaFaces;
					VrStep(3);
				}
			}

			bool alphaToCoverage = BeginAlphaToCoverage();
			// OpenBVE VR: without it (no MSAA; a platform monitor's picture) a cut-out ends where it's half see-through, as with it
			if (!alphaToCoverage && OpenBveApi.Textures.VrSoftMap.On) SetAlphaFunc(AlphaFunction.Greater, 0.5f);
			OpaqueDrawCalls = 0;
			AlphaDrawCalls = 0;
			RenderOpaqueFaces(opaqueFaces);
			EndAlphaToCoverage(alphaToCoverage);
			VrStep(4);
			if (VrEyeActive && VrTexArray.Active)
			{
				OpaqueDrawCalls += VrTexArray.Draw(this);
				lastObjectState = null;
			}
			VrStep(5);

			// alpha face
			ResetOpenGlState();

			if (Interface.CurrentOptions.TransparencyMode == TransparencyMode.Performance)
			{
				SetBlendFunc();
				SetAlphaFunc(AlphaFunction.Greater, 0.0f);
				GL.DepthMask(false);

				VrCarCut.Draw(this, alphaFaces); // OpenBVE VR: RenderAlphaFaces, but for what the route draws inside your car
			}
			else
			{
				UnsetBlendFunc();
				SetAlphaFunc(AlphaFunction.Equal, 1.0f);
				GL.DepthMask(true);

				VrCarCut.Draw(this, alphaFaces, true);

				SetBlendFunc();
				SetAlphaFunc(AlphaFunction.Less, 1.0f);
				GL.DepthMask(false);

				VrCarCut.Draw(this, alphaFaces, blend: true);
			}
			VrStep(6);

			// motion blur
			ResetOpenGlState();
			SetAlphaFunc(AlphaFunction.Greater, 0.0f);
			GL.Disable(EnableCap.DepthTest);
			GL.DepthMask(false);
			OptionLighting = false;

			// No motion blur in VR: it smears the whole view and works on the window's buffer.
			if (Interface.CurrentOptions.MotionBlur != MotionBlurMode.None && !VrEyeActive)
			{
				DefaultShader.Deactivate();
                MotionBlur.RenderFullscreen(Interface.CurrentOptions.MotionBlur, FrameRate, Math.Abs(Camera.CurrentSpeed));
			}

			// particle sources
			SetBlendFunc();
			SetAlphaFunc(AlphaFunction.Greater, 0.0f);
			if(CurrentInterface != InterfaceType.GLMainMenu)
			{
				foreach (TrainBase train in Program.TrainManager.Trains)
				{
					train.UpdateParticleSources(TimeElapsed);
				}

				// ReSharper disable once PossibleInvalidCastExceptionInForeachLoop
				foreach (ScriptedTrain scriptedTrain in Program.TrainManager.TFOs)
				{
					scriptedTrain.UpdateParticleSources(TimeElapsed);
				}
				
			}

			if (Interface.CurrentOptions.ShowEvents)
			{
				if (Math.Abs(CameraTrackFollower.TrackPosition - events.LastTrackPosition) > 50)
				{
					events.LastTrackPosition = CameraTrackFollower.TrackPosition;
					CubesToDraw.Clear();
					for (int i = 0; i < Program.CurrentRoute.Tracks.Count; i++)
					{
						int railIndex = Program.CurrentRoute.Tracks.ElementAt(i).Key;
						events.FindEvents(railIndex);
					}
				}

				foreach (KeyValuePair<Texture, HashSet<Vector3>> cubes in CubesToDraw)
				{
					if (cubes.Value.Count == 0)
					{
						continue;
					}

					Vector3[] positions = new Vector3[cubes.Value.Count];
					cubes.Value.CopyTo(positions);
					DrawMarkerCubes(positions, Camera.AbsoluteDirection, Camera.AbsoluteUp, Camera.AbsoluteSide, 0.2, Camera.AbsolutePosition, cubes.Key);
				}
			}

			// overlay (cab / interior) layer
			Fog.Enabled = false;
			UpdateViewport(ViewportChangeMode.ChangeToCab);

			/*
			 * We must reset the shader between overlay and world layers for correct lighting results.
			 * Additionally, the viewport change updates the projection matrix
			 */
			DefaultShader.Activate();
			ResetShader(DefaultShader);
			DefaultShader.SetCurrentProjectionMatrix(CurrentProjectionMatrix);

            CurrentViewMatrix = Matrix4D.LookAt(Vector3.Zero, new Vector3(Camera.AbsoluteDirection.X, Camera.AbsoluteDirection.Y, -Camera.AbsoluteDirection.Z), new Vector3(Camera.AbsoluteUp.X, Camera.AbsoluteUp.Y, -Camera.AbsoluteUp.Z));
			
			if (Camera.CurrentRestriction == CameraRestrictionMode.NotAvailable || Camera.CurrentRestriction == CameraRestrictionMode.Restricted3D)
			{
				ResetOpenGlState(); // TODO: inserted
				if (!VrOneSpace)
				{
					GL.ClearDepth(ReversedDepth ? 0.0 : 1.0); // OpenBVE VR: the eyes' far end is 0
					GL.Clear(ClearBufferMask.DepthBufferBit);
					GL.ClearDepth(1.0);
				}
				OptionLighting = true;
				Color24 prevOptionAmbientColor = Lighting.OptionAmbientColor;
				Color24 prevOptionDiffuseColor = Lighting.OptionDiffuseColor;
				Lighting.OptionAmbientColor = Color24.LightGrey;
				Lighting.OptionDiffuseColor = Color24.LightGrey;

				DefaultShader.SetIsLight(true);
				TransformedLightPosition = new Vector3(Lighting.OptionLightPosition.X, Lighting.OptionLightPosition.Y, -Lighting.OptionLightPosition.Z);
				DefaultShader.SetLightPosition(TransformedLightPosition);
				DefaultShader.SetLightAmbient(Lighting.OptionAmbientColor);
				DefaultShader.SetLightDiffuse(Lighting.OptionDiffuseColor);
				DefaultShader.SetLightSpecular(Lighting.OptionSpecularColor);
				DefaultShader.SetLightModel(Lighting.LightModel);

                // overlay opaque face
                bool overlayAlphaToCoverage = BeginAlphaToCoverage();
                RenderOpaqueFaces(overlayOpaqueFaces);
                EndAlphaToCoverage(overlayAlphaToCoverage);
				// OpenBVE VR: the cab's faces on the texture-array path (DESIGN §17.40)
				if (VrEyeActive && VrTexArray.Active)
				{
					OpaqueDrawCalls += VrTexArray.Draw(this, true);
					lastObjectState = null;
				}

				// OpenBVE VR: the player's hands, after the cab's solid faces and before its glass.
				if (VrEyeActive)
				{
					VrHands.Draw(this);
					lastVAO = -1;
					lastObjectState = null;
				}

				// overlay alpha face
				ResetOpenGlState();
				if (Interface.CurrentOptions.TransparencyMode == TransparencyMode.Performance)
				{
					SetBlendFunc();
					SetAlphaFunc(AlphaFunction.Greater, 0.0f);
					GL.DepthMask(false);

					RenderAlphaFaces(overlayAlphaFaces);
				}
				else
				{
					UnsetBlendFunc();
					SetAlphaFunc(AlphaFunction.Equal, 1.0f);
					GL.DepthMask(true);

					RenderAlphaFaces(overlayAlphaFaces, true);

					SetBlendFunc();
					SetAlphaFunc(AlphaFunction.Less, 1.0f);
					GL.DepthMask(false);

					RenderAlphaFaces(overlayAlphaFaces, qualityBlendPass: true);
				}

				Lighting.OptionAmbientColor = prevOptionAmbientColor;
				Lighting.OptionDiffuseColor = prevOptionDiffuseColor;
				Lighting.Initialize();
			}
			else
			{
				/*
                 * Render 2D Cab
                 * This is actually an animated object generated on the fly and held in memory
                 */
				ResetOpenGlState();
				OptionLighting = false;
				DefaultShader.SetIsLight(false);

                SetBlendFunc();
				UnsetAlphaFunc();
				GL.Disable(EnableCap.DepthTest);
				GL.DepthMask(false);
				if (!VrEyeActive || VrWalk.Seated) RenderAlphaFaces(overlayAlphaFaces); // OpenBVE VR: only from the seat it's drawn for
				if (VrEyeActive)
				{
					VrHands.Draw(this);
					lastVAO = -1;
					lastObjectState = null;
				}
			}
			OptionLighting = false;
			VrStep(7);
			if (VrEyeActive)
			{
				// In VR the HUD goes on the desktop mirror; the eyes only get the frame-time lines.
				// Touch picking is by mouse on the window, so it is not drawn per eye either.
				DrawVrStats();
				ResetOpenGlState();
				UnsetAlphaFunc();
				SetBlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
				GL.Disable(EnableCap.DepthTest);
			}
			else
			{
				// render touch
				Touch.RenderScene();

				// render overlays
				ResetOpenGlState();
				UnsetAlphaFunc();
				SetBlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha); //FIXME: Remove when text switches between two renderer types
				GL.Disable(EnableCap.DepthTest);
				overlays.Render(RealTimeElapsed);
			}
			switch (CurrentInterface)
			{
				case InterfaceType.Menu:
				case InterfaceType.GLMainMenu:
					Game.Menu.Draw(TimeElapsed);
					break;
				case InterfaceType.SwitchChangeMap:
					Game.SwitchChangeDialog.Draw();
					break;
			}
			OptionLighting = true;
		}

		public NewRenderer(HostInterface currentHost, BaseOptions CurrentOptions, FileSystem fileSystem) : base(currentHost, CurrentOptions, fileSystem)
		{
		}
	}
}
