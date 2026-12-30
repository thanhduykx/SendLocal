using System.Net;
using SendLocal.Core;
using SendLocal.Web;

namespace SendLocal.App;

/// <summary>Anything in the "send to" list: a PC running SendLocal, or a phone that has the web page open.</summary>
public abstract record SendTarget(string Id, string Name, IPAddress Address, string Kind, string Icon);

public sealed record PcTarget(Peer Peer)
    : SendTarget(Peer.Id, Peer.Name, Peer.EndPoint.Address, "Máy tính", "\uE7F4");

public sealed record PhoneTarget(PhoneVisitor Visitor)
    : SendTarget($"phone:{Visitor.Address}", Visitor.Name, Visitor.Address, "Đang mở trang web", "\uE8EA");
