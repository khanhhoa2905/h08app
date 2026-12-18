namespace H08Multispectral;

public sealed class MotorController
{
    private readonly LightController _lightController;
    private bool _requestedMotorOn;

    public MotorController(LightController lightController)
    {
        _lightController = lightController;
    }

    public bool IsConnected => _lightController.IsConnected;

    public bool IsConfirmationPending => _lightController.MotorConfirmationPending;

    public bool IsMotorOn => _lightController.HasConfirmedMotorState
        ? _lightController.ConfirmedMotorOn
        : _requestedMotorOn;

    public string LastCommand => _lightController.LastCommand;

    public void MotorOn()
    {
        _lightController.SendCommand("MOTOR,ON");
        _requestedMotorOn = true;
    }

    public void MotorOff()
    {
        _lightController.SendCommand("MOTOR,OFF");
        _requestedMotorOn = false;
    }

    public void ToggleMotor()
    {
        if (IsMotorOn)
        {
            MotorOff();
            return;
        }

        MotorOn();
    }
}
