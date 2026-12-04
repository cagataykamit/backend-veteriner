using System.Text;

namespace Vetinity.Bridge.Hl7;

/// <summary>Onay (ACK) mesajı. Köprü her mesajı ham sakladığı için kuyruğa yazılabilen mesaja AA (kabul) döner; yazılamazsa AE (cihaz yeniden dener).</summary>
public static class Hl7Ack
{
    public static byte[] Create(Hl7Message? message, bool accepted, DateTime nowLocal)
    {
        var msh = message?.First("MSH");
        var controlId = message?.Field(msh, 10) ?? string.Empty;
        var version = message?.Field(msh, 12) ?? "2.5";
        var trigger = message?.Component(msh, 9, 2) ?? string.Empty;
        var text = string.Concat(
            $"MSH|^~\\&|VETINITY|KOPRU|{message?.Field(msh, 3)}|{message?.Field(msh, 4)}|{nowLocal:yyyyMMddHHmmss}||ACK^{trigger}^ACK|",
            $"ACK{controlId}|P|{version}\r",
            $"MSA|{(accepted ? "AA" : "AE")}|{controlId}\r");
        return Encoding.ASCII.GetBytes(text);
    }
}
