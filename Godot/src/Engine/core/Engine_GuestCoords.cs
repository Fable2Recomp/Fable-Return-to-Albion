using Godot;

namespace Refii.Core;

/// <summary>
/// Single DRY coordinate conversion between the guest's right-handed Z-up world (+Y forward,
/// X mirrored relative to Godot) and Godot's right-handed Y-up world (-Z forward).
/// </summary>
public static class Engine_GuestCoords
{
	public static Vector3 GuestToGodot(Vector3 guest) => new(-guest.X, guest.Z, guest.Y);

	public static Vector3 GodotToGuest(Vector3 godot) => new(-godot.X, godot.Z, godot.Y);

	public static Basis GuestToGodotBasis(Vector3 forwardGuest, Vector3 upGuest)
	{
		Vector3 forward = GuestToGodot(forwardGuest).Normalized();
		Vector3 up = GuestToGodot(upGuest).Normalized();
		if (forward.LengthSquared() < 1e-6f || up.LengthSquared() < 1e-6f)
		{
			return Basis.Identity;
		}
		Vector3 back = -forward;
		Vector3 right = up.Cross(back);
		if (right.LengthSquared() < 1e-6f)
		{
			return Basis.Identity;
		}
		right = right.Normalized();
		Vector3 orthoUp = back.Cross(right).Normalized();
		return new Basis(right, orthoUp, back);
	}
}
