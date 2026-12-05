namespace H08Multispectral;

public sealed class MotorController
{
    private readonly LightController _lightController;
    private bool _isMotorOn;

    public MotorController(LightController lightController)
    {
        _lightController = lightController;
    }

    public bool IsConnected => _lightController.IsConnected;

    public bool IsMotorOn => _isMotorOn;

    public string LastCommand => _lightController.LastCommand;

    public void MotorOn()
    {
        _lightController.SendCommand("MOTOR,ON");
        _isMotorOn = true;
    }

    public void MotorOff()
    {
        _lightController.SendCommand("MOTOR,OFF");
        _isMotorOn = false;
    }

    public void ToggleMotor()
    {
        if (_isMotorOn)
        {
            MotorOff();
            return;
        }

        MotorOn();
    }
}
