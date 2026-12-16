namespace WindowsTools.Modules.Tools.PortManager;

/// <summary>
/// Maps native TCP state values to localization resource keys under <c>PortManager_State_*</c>.
/// </summary>
internal static class PortStateKeys
{
    internal const string UdpListen = "PortManager_State_UdpListen";
    internal const string Unknown = "PortManager_State_Unknown";

    internal static string ForTcp(int stateValue) => stateValue switch
    {
        1 => "PortManager_State_Closed",
        2 => "PortManager_State_Listen",
        3 => "PortManager_State_SynSent",
        4 => "PortManager_State_SynReceived",
        5 => "PortManager_State_Established",
        6 => "PortManager_State_FinWait1",
        7 => "PortManager_State_FinWait2",
        8 => "PortManager_State_CloseWait",
        9 => "PortManager_State_Closing",
        10 => "PortManager_State_LastAck",
        11 => "PortManager_State_TimeWait",
        12 => "PortManager_State_DeleteTcb",
        _ => Unknown,
    };
}
