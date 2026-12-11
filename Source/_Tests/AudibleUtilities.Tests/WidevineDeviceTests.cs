using AudibleUtilities.Widevine;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Numerics;

namespace AudibleUtilities.Tests;

[TestClass]
public class WidevineDeviceTests
{
	[TestMethod]
	public void PssSha1Signer_pads_short_signature_to_modulus_length()
	{
		// A signature whose encoded value omits leading zero bytes.
		var shortSignature = new BigInteger([0x12, 0x34], isUnsigned: true, isBigEndian: true);

		// Pad it to the four-byte modulus length, as the signer must do for RSA signatures.
		var signature = Device.PssSha1Signer.PadSignature(
			shortSignature,
			modulusLength: 4);

		// The bytes are right-aligned, with zeroes filling the missing leading bytes.
		CollectionAssert.AreEqual(new byte[] { 0x00, 0x00, 0x12, 0x34 }, signature);
	}
}
