// OpenBVE VR: the newer trains' reverser, a small arrow beside the master controller, turned by hand (DESIGN §17.43).
//
// The R142, the R142As and the R211A only have it painted on the console's photo. vr.xml's <Reverser> says where, in the
// photo's pixels, and at load an arrow that stands up and turns is made from that same picture (VrCabLift.MakeArrow), with
// the painted one covered by a clean bit of the console next to it. Nothing of a train's files is changed or shipped.
//
// It shows the train's reverser whatever set it (the hand, the thumbstick, the keyboard). By hand: pinch it with the thumb
// and finger (the index trigger) and twist, or slide it round, one position each way (VrCabHandle).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using OpenBveApi.Math;
using OpenBveApi.Objects;
using TrainManager.Trains;
using Vector3 = OpenBveApi.Math.Vector3;

namespace OpenBve.Graphics
{
	internal static class VrReverser
	{
		/// <summary>The kit has a &lt;Reverser&gt; (made or not).</summary>
		internal static bool Wanted;
		/// <summary>The arrow in the driver's cab, null if this train has none.</summary>
		internal static VrCabLift.Arrow Arrow;
		internal static AnimatedObject Part => Arrow?.Part;

		internal static void Reset()
		{
			Wanted = false;
			Arrow = null;
		}

		internal static void Configure(TrainBase train, XmlElement e)
		{
			Wanted = true;
			double[] size = Numbers(e, "size"), pivot = Numbers(e, "pivot"), neutral = Numbers(e, "neutral"), forward = Numbers(e, "forward"), clean = Numbers(e, "clean");
			double[] arrow = Numbers(e, "arrow"), cover = Numbers(e, "cover"), shape = Numbers(e, "shape"), mark = Numbers(e, "mark");
			if (size.Length != 2 || pivot.Length != 2 || neutral.Length != 2 || forward.Length != 2 || clean.Length != 2 || arrow.Length < 6 || arrow.Length % 2 != 0 || shape.Length != arrow.Length || cover.Length < 6 || cover.Length % 2 != 0)
			{
				Program.FileSystem.AppendToLogFile("VR: vr.xml <Reverser> needs size, pivot, neutral, forward and clean (x,y) arrow and cover (three points or more) and a shape with arrow's corners; not made.");
				return;
			}
			Arrow = VrCabLift.MakeArrow(train, e.GetAttribute("part"), e.GetAttribute("photo"), size, pivot, Array.ConvertAll(shape, mm => 0.001 * mm), arrow, neutral, forward, cover, clean, mark, VrCabKit.Num(e, "rise", 0.012), e.GetAttribute("top") == "1");
			if (Arrow != null) VrCabKit.AddTo(train, -1, new List<AnimatedObject> { Arrow.Cover, Arrow.Part });
		}

		private static double[] Numbers(XmlElement e, string name)
		{
			List<double> n = new List<double>();
			foreach (string s in e.GetAttribute(name).Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
			{
				if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return new double[0];
				n.Add(v);
			}
			return n.ToArray();
		}
	}
}
