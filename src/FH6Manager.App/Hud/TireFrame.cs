namespace FH6Manager.App.Hud;

public readonly record struct TireFrame(
    float FrontLeft,
    float FrontRight,
    float RearLeft,
    float RearRight,
    float SlipFrontLeft,
    float SlipFrontRight,
    float SlipRearLeft,
    float SlipRearRight,
    string Unit);
