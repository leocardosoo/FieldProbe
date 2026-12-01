namespace FieldProbe.Drivers.Modbus;

/// <summary>Exception reply from the Modbus slave (function code with bit 0x80).</summary>
public sealed class ModbusException : Exception
{
    public ModbusException(byte functionCode, byte exceptionCode)
        : base(R.F("Modbus.ExcecaoModbusEmFC", exceptionCode, functionCode, Describe(exceptionCode)))
    {
        FunctionCode = functionCode;
        ExceptionCode = exceptionCode;
    }

    public byte FunctionCode { get; }

    public byte ExceptionCode { get; }

    public static string Describe(byte code) => code switch
    {
        0x01 => R.T("Modbus.IllegalFunctionFuncaoNaoSuportada"),
        0x02 => R.T("Modbus.IllegalDataAddressEnderecoNao"),
        0x03 => R.T("Modbus.IllegalDataValueValorOu"),
        0x04 => R.T("Modbus2.ServerDeviceFailureFalhaInterna"),
        0x05 => R.T("Modbus.AcknowledgeProcessandoTenteDepois"),
        0x06 => R.T("Modbus2.ServerDeviceBusyDeviceOcupado"),
        0x08 => "Memory Parity Error",
        0x0A => R.T("Modbus.GatewayPathUnavailableGatewaySem"),
        0x0B => R.T("Modbus.GatewayTargetFailedToRespond"),
        _ => R.T("Modbus.CodigoDesconhecido")
    };
}
