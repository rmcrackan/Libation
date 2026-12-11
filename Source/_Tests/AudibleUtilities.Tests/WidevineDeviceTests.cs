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

	[TestMethod]
	public void PssSha1Signer_preserves_signature_that_is_already_modulus_length()
	{
		// A signature that already has the modulus length.
		var properSignature = new BigInteger([0x80, 0x34, 0x56, 0x78], isUnsigned: true, isBigEndian: true);

		// Padding should leave an already-correctly-sized signature unchanged.
		var signature = Device.PssSha1Signer.PadSignature(
			properSignature,
			modulusLength: 4);

		CollectionAssert.AreEqual(new byte[] { 0x80, 0x34, 0x56, 0x78 }, signature);
	}
}
