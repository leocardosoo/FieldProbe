namespace FieldProbe.Drivers.Mitsubishi;

/// <summary>O CLP respondeu com código de término (end code) diferente de zero.</summary>
public sealed class McException : Exception
{
    public McException(ushort endCode, string context)
        : base(R.F("Mc.OCLPRecusouOPedido", context, endCode, Describe(endCode)))
    {
        EndCode = endCode;
    }

    public ushort EndCode { get; }

    /// <summary>Explicação dos códigos de erro mais comuns do MC Protocol (Q/L, iQ-R e iQ-F).</summary>
    public static string Describe(ushort code) => code switch
    {
        0x0000 => R.T("Mc.SemErro"),
        0x0055 => R.T("Mc.EscritaComACPUEm"),
        0xC050 => R.T("Mc.OCLPEstaConfiguradoPara"),
        0xC051 or 0xC052 or 0xC053 or 0xC054 => R.T("Mc.QuantidadeDePontosForaDo"),
        0xC056 => R.T("Mc.EnderecoAlemDoFimDo"),
        0xC058 => R.T("Mc.TamanhoDosDadosNaoConfere"),
        0xC059 => R.T("Mc.ComandoNaoSuportadoPorEsta"),
        0xC05B => R.T("Mc.EsteDispositivoNaoPodeSer"),
        0xC05C => R.T("Mc.PedidoComConteudoInvalidoPor"),
        0xC05F => R.T("Mc.OPedidoNaoPodeSer"),
        0xC060 => R.T("Mc.PedidoComConteudoInvalidoEspecificacao"),
        0xC061 => R.T("Mc.TamanhoDoPedidoNaoConfere"),
        0xC0B5 => R.T("Mc.ACPUNaoConsegueTratar"),
        0xC200 or 0xC201 or 0xC204 => R.T("Mc.PortaProtegidaPorSenhaRemota"),
        0x4030 or 0x4031 => R.T("Mc.DispositivoForaDaFaixaConfigurada"),
        0x4040 or 0x4041 or 0x4042 or 0x4043 => R.T("Mc.ErroNoModuloOuNa"),
        _ => R.T("Mc.ConsulteATabelaDeCodigos")
    };
}
