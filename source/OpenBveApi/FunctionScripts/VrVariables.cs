namespace OpenBveApi.FunctionScripting
{
	/// <summary>OpenBVE VR: the values behind the vrcontrol[n] and vrstate[n] animation variables (DESIGN §11b).</summary>
	public static class VrVariables
	{
		/// <summary>vrcontrol[n]: position of VR control n (a button's pushed-in depth 0-1, a switch position). Written by the hands.</summary>
		public static readonly double[] Control = new double[256];
		/// <summary>vrstate[n]: output of a VR system (a lamp, an indicator). Written by the VR systems.</summary>
		public static readonly double[] State = new double[256];

		/// <summary>Reads one of the arrays; 0 outside it.</summary>
		public static double Get(double[] values, double index)
		{
			int n = (int)System.Math.Round(index);
			return n >= 0 && n < values.Length ? values[n] : 0.0;
		}
	}
}
