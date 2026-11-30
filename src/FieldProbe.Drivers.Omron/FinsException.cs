namespace FieldProbe.Drivers.Omron;

/// <summary>O CLP respondeu com código de término (end code) FINS diferente de zero.</summary>
public sealed class FinsException : Exception
{
    public FinsException(ushort endCode, string context)
        : base(R.F("Fins.OCLPRecusouOPedido", context, endCode, Describe(endCode)))
    {
        EndCode = endCode;
    }

    public ushort EndCode { get; }

    /// <summary>
    /// Separa o código real dos sinalizadores: no 1º byte o bit 7 indica erro de repasse na rede;
    /// no 2º byte os bits 6 e 7 só avisam que a CPU tem erro (não fatal / fatal), mesmo com o pedido OK.
    /// </summary>
    public static (ushort Code, bool RelayError, bool NonFatal, bool Fatal) Split(byte mres, byte sres) =>
        ((ushort)(((mres & 0x7F) << 8) | (sres & 0x3F)), (mres & 0x80) != 0, (sres & 0x40) != 0, (sres & 0x80) != 0);

    /// <summary>Explicação dos códigos de término FINS mais comuns.</summary>
    public static string Describe(ushort code) => code switch
    {
        0x0000 => R.T("Fins.SemErro"),
        0x0001 => R.T("Fins.ServicoCancelado"),
        0x0101 or 0x0102 or 0x0103 => R.T("Fins.ONoLocalNaoEsta"),
        0x0105 => R.T("Fins.NumeroDeNoRepetidoOu"),
        0x0201 or 0x0202 => R.T("Fins.ONoDeDestinoNao"),
        0x0204 => R.T("Fins.ONoDeDestinoEsta"),
        0x0205 => R.T("Fins.OCLPNaoRespondeuA"),
        0x0301 or 0x0302 => R.T("Fins.ErroNoModuloDeComunicacao"),
        0x0401 => R.T("Fins.ComandoFINSNaoDefinido"),
        0x0402 => R.T("Fins.ComandoNaoSuportadoPorEste"),
        0x0501 or 0x0502 or 0x0503 or 0x0504 => R.T("Fins.ErroDeRoteamentoEntreRedes"),
        0x1001 => R.T("Fins.PedidoLongoDemais"),
        0x1002 => R.T("Fins.PedidoCurtoDemais"),
        0x1003 => R.T("Fins.QuantidadeDeElementosNaoConfere"),
        0x1004 => R.T("Fins.FormatoDoComandoInvalido"),
        0x1005 => R.T("Fins.ErroNoCabecalhoDoPedido"),
        0x1101 => R.T("Fins.AreaDeMemoriaInexistenteNeste"),
        0x1103 => R.T("Fins.EnderecoForaDaFaixaDa"),
        0x1104 => R.T("Fins.OPedidoPassaDoFim"),
        0x110B => R.T("Fins.RespostaLongaDemaisPecaMenos"),
        0x110C => R.T("Fins.ParametroInvalido"),
        0x2002 => R.T("Fins.AreaProtegida"),
        0x2101 => R.T("Fins.AreaSomenteLeitura"),
        0x2102 or 0x2103 => R.T("Fins.AreaProtegidaContraEscrita"),
        0x2201 or 0x2202 => R.T("Fins.NaoEPossivelExecutarNo"),
        0x2205 => R.T("Fins.ACPUEstaEmModo"),
        0x2301 or 0x2302 => R.T("Fins.UnidadeDeMemoriaCartaoAusente"),
        0x2601 or 0x2602 => R.T("Fins.AreaDeMemoriaSemAcesso"),
        _ => R.T("Fins.ConsulteATabelaDeCodigos")
    };

    /// <summary>Erros do cabeçalho FINS/TCP (campo "error code" do handshake).</summary>
    public static string DescribeTcp(uint code) => code switch
    {
        0x01 => R.T("Fins.OCabecalhoNaoEFINS"),
        0x02 => R.T("Fins.TamanhoDeDadosLongoDemais"),
        0x03 => R.T("Fins.ComandoFINSTCPNaoSuportado"),
        0x20 => R.T("Fins.TodasAsConexoesFINSTCP"),
        0x21 => R.T("Fins.ONoEscolhidoJaEsta"),
        0x22 => R.T("Fins.AcessoANoProtegidoDe"),
        0x23 => R.T("Fins.NoDoClienteForaDa"),
        0x24 => R.T("Fins.OMesmoNoJaE"),
        0x25 => R.T("Fins.TodosOsNumerosDeNo"),
        _ => R.F("Fins.ErroFINSTCP0x", code)
    };
}
