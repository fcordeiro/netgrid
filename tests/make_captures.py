"""Gera capturas com quantidades conhecidas de cada problema (Ethernet e Wi-Fi no formato do pktmon)."""
import struct, sys, os
PC, SRV, DNS = bytes([192,168,0,10]), bytes([203,0,113,5]), bytes([192,168,0,1])
M1, M2 = bytes.fromhex('24b2b93c4923'), bytes.fromhex('105a958ed6e8')
EXPECT = dict(RetransIn=7, RetransOut=3, WindowFullByRemote=4, WindowFullByUs=2, DupAckOut=12, DnsCount=9, DnsSlow=2,
    DnsServFail=2, DnsNx=1, DnsRefused=1, DnsNoAnswer=3, Connects=14, V6Connects=3, V6Dead=3, TooBig=3, TooBigMtu=1400,
    DhcpServers=['192.168.0.1', '192.168.0.254'])
def ck(b):
    b += b'\0' * (len(b) % 2); s = sum(struct.unpack('>%dH' % (len(b)//2), b))
    while s >> 16: s = (s & 0xffff) + (s >> 16)
    return ~s & 0xffff
ident = 0
def ip(src, dst, proto, pl):
    global ident; ident += 1
    h = struct.pack('>BBHHHBBH4s4s', 0x45, 0, 20+len(pl), ident & 0xffff, 0x4000, 64, proto, 0, src, dst)
    return h[:10] + struct.pack('>H', ck(h)) + h[12:] + pl
def tcp(src, dst, sp, dp, seq, ack, fl, win, data=b'', opt=b''):
    h = struct.pack('>HHIIBBHHH', sp, dp, seq & 0xffffffff, ack & 0xffffffff, (5+len(opt)//4) << 4, fl, win, 0, 0) + opt + data
    c = ck(src + dst + struct.pack('>BBH', 0, 6, len(h)) + h); return ip(src, dst, 6, h[:16] + struct.pack('>H', c) + h[18:])
pk = []; t = [1000.0]
def add(p, dt=0.001): t[0] += dt; pk.append((t[0], p))
def conn(sp, cw=60000, sw=60000):
    add(tcp(PC, SRV, sp, 443, 100, 0, 2, cw, opt=b'\x02\x04\x05\xb4')); add(tcp(SRV, PC, 443, sp, 500, 101, 0x12, sw, opt=b'\x02\x04\x05\xb4'), .02); add(tcp(PC, SRV, sp, 443, 101, 501, 0x10, cw))
def down(sp, n, seq, cw=60000):
    for i in range(n): add(tcp(SRV, PC, 443, sp, seq, 101, 0x10, 60000, b'x'*1000)); seq += 1000; add(tcp(PC, SRV, sp, 443, 101, seq, 0x10, cw))
    return seq
# tráfego limpo + 7 reenvios do servidor (sem ACK intermediário, 400 ms depois)
conn(50001); s = down(50001, 300, 501)
for _ in range(7):
    d = tcp(SRV, PC, 443, 50001, s, 101, 0x10, 60000, b'y'*1000); add(d); add(tcp(SRV, PC, 443, 50001, s, 101, 0x10, 60000, b'y'*1000), .4); s += 1000; add(tcp(PC, SRV, 50001, 443, 101, s, 0x10, 60000))
# 3 reenvios nossos
conn(50002); q = 101
for _ in range(3):
    for _ in range(2): add(tcp(PC, SRV, 50002, 443, q, 501, 0x10, 60000, b'z'*500), .4)
    q += 500; add(tcp(SRV, PC, 443, 50002, 501, q, 0x10, 60000))
# 4x o servidor enche nossa janela de 3000; 2x enchemos a dele
conn(50003, cw=3000); s = 501
for _ in range(4):
    for _ in range(3): add(tcp(SRV, PC, 443, 50003, s, 101, 0x10, 60000, b'w'*1000)); s += 1000
    add(tcp(PC, SRV, 50003, 443, 101, s, 0x10, 3000))
conn(50004, sw=2000); q = 101
for _ in range(2):
    for _ in range(2): add(tcp(PC, SRV, 50004, 443, q, 501, 0x10, 60000, b'v'*1000)); q += 1000
    add(tcp(SRV, PC, 443, 50004, 501, q, 0x10, 2000))
# 12 ACKs duplicados nossos
conn(50005); s = down(50005, 5, 501)
for _ in range(12): add(tcp(PC, SRV, 50005, 443, 101, s, 0x10, 60000))
# DNS: 3 rápidas e 2 lentas
for i, d in enumerate([.01, .02, .015, .8, 1.2]):
    qn = b'\x05teste\x03com\0' + struct.pack('>HH', 1, 1); sp = 40000 + i
    def udp(a, b, x, y, p): return ip(a, b, 17, struct.pack('>HHHH', x, y, 8+len(p), 0) + p)
    add(udp(PC, DNS, sp, 53, struct.pack('>HHHHHH', i+1, 0x100, 1, 0, 0, 0) + qn)); add(udp(DNS, PC, 53, sp, struct.pack('>HHHHHH', i+1, 0x8180, 1, 1, 0, 0) + qn + b'\xc0\x0c' + struct.pack('>HHIH', 1, 1, 60, 4) + SRV), d)
def ip6(src, dst, nh, pl): return struct.pack('>IHBB', 0x60000000, len(pl), nh, 64) + src + dst + pl
def udp(a, b, x, y, p): return ip(a, b, 17, struct.pack('>HHHH', x, y, 8+len(p), 0) + p)
def ask(i, name, rc=None, answer=True):   # consulta de DNS com erro ou sem resposta
    qn = b''.join(bytes([len(p)]) + p.encode() for p in name.split('.')) + b'\0' + struct.pack('>HH', 1, 1)
    add(udp(PC, DNS, 41000+i, 53, struct.pack('>HHHHHH', 900+i, 0x100, 1, 0, 0, 0) + qn))
    if answer: add(udp(DNS, PC, 53, 41000+i, struct.pack('>HHHHHH', 900+i, 0x8180 | rc, 1, 0, 0, 0) + qn), .02)
for i, (n, rc) in enumerate([('falha.com', 2), ('falha.com', 2), ('nada.com', 3), ('nega.com', 5)]): ask(i, n, rc)
for i in range(3): ask(10+i, 'mudo.com', answer=False)
SLOW, DEAD, REFU, LANP = bytes([198,51,100,7]), bytes([198,51,100,8]), bytes([198,51,100,9]), bytes([192,168,0,77])
# servidor distante e lento: 500 ms para conectar, 900 ms para responder, em 3 conexões
for i in range(3):
    p = 51000+i; add(tcp(PC, SLOW, p, 443, 100, 0, 2, 60000)); add(tcp(SLOW, PC, 443, p, 500, 101, 0x12, 60000), .5); add(tcp(PC, SLOW, p, 443, 101, 501, 0x10, 60000))
    add(tcp(PC, SLOW, p, 443, 101, 501, 0x18, 60000, b'q'*300)); add(tcp(SLOW, PC, 443, p, 501, 401, 0x18, 60000, b'r'*300), 1.4)
# 2 conexões sem resposta (3 pedidos cada), 1 recusada com insistência, 1 pedido único abandonado (não conta)
for p in (52001, 52002):
    for d in (.001, 1, 2): add(tcp(PC, DEAD, p, 8443, 100, 0, 2, 60000), d)
for _ in range(3): add(tcp(PC, REFU, 52003, 25, 100, 0, 2, 60000), .5); add(tcp(REFU, PC, 25, 52003, 0, 101, 0x14, 0), .03)
add(tcp(PC, LANP, 52004, 9100, 100, 0, 2, 60000))
P6, S6 = bytes.fromhex('20010db8000000000000000000000010'), bytes.fromhex('20010db8ffff00000000000000000005'); v6 = set()
for p in (53001, 53002, 53003):
    h = struct.pack('>HHIIBBHHH', p, 443, 100, 0, 0x50, 2, 60000, 0, 0)
    for d in (.001, 1): add(ip6(P6, S6, 6, h), d)
# aviso de pacote grande por TCP (conta) e por ping (é o teste do próprio NetGrid: não conta)
for proto in (6, 6, 6, 1):
    inner = ip(PC, SRV, proto, struct.pack('>HHI', 50001, 443, 1) if proto == 6 else b'\x08\0\0\0\0\x01\0\x01')
    b = struct.pack('>BBHHH', 3, 4, 0, 0, 1400) + inner; add(ip(DNS, PC, 1, b[:2] + struct.pack('>H', ck(b)) + b[4:]))
# dois servidores DHCP respondem; um terceiro anúncio repetido não conta de novo
for srv in (1, 254, 1):
    s_ = bytes([192,168,0,srv]); o = bytes([2,1,6,0]) + b'\1\2\3\4' + b'\0\0\x80\0' + b'\0'*4 + PC + s_ + b'\0'*4 + M1 + b'\0'*202 + bytes([0x63,0x82,0x53,0x63, 53,1,2, 54,4]) + s_ + b'\xff'
    add(udp(s_, b'\xff'*4, 67, 68, o))
# ARP: 192.168.0.50 alterna entre dois aparelhos (conflito); 192.168.0.60 só trocou de aparelho uma vez (não é)
def arp(ipb, mac): add((0x0806, struct.pack('>HHBBH', 1, 0x800, 6, 4, 2) + mac + ipb + M1 + PC))
A, B = bytes.fromhex('aa0000000001'), bytes.fromhex('bb0000000002')
for m_ in (A, B, A): arp(bytes([192,168,0,50]), m_)
for m_ in (A, B): arp(bytes([192,168,0,60]), m_)
add(tcp(SRV, PC, 443, 50001, 1, 1, 0x10, 60000), 4)   # tempo no fim: sem isso, "sem resposta" seria só o fim da captura
def write(path, wifi, snap=65535):
    def blk(ty, b): b += b'\0' * (-len(b) % 4); n = len(b) + 12; return struct.pack('<II', ty, n) + b + struct.pack('<I', n)
    o = blk(0x0A0D0D0A, struct.pack('<IHHq', 0x1A2B3C4D, 1, 0, -1)) + blk(1, struct.pack('<HHI', 1, 0, 0)); o = [o]
    for ts, p in pk:
        ty = 0x0800
        if isinstance(p, tuple): ty, p = p
        elif p[0] >> 4 == 6: ty = 0x86dd
        out = p[12:16] == PC or p[8:24] == P6 or ty == 0x0806; E = struct.pack('>H', ty)
        if wifi: f = (b'\x08\x41' if out else b'\x08\x42') + b'\0\0' + (M2 + M1 + M2 if out else M1 + M2 + M2) + b'\0\0' + b'\xaa\xaa\x03\0\0\0' + E + p
        else: f = (M2 + M1 if out else M1 + M2) + E + p
        for k in range(2 if wifi else 1):   # o Wi-Fi sai duplicado, como em captura com vários componentes
            u = int((ts + k * 0.00002) * 1e6); o.append(blk(6, struct.pack('<IIIII', 0, u >> 32, u & 0xffffffff, min(len(f), snap), len(f)) + f[:snap]))
    open(path, 'wb').write(b''.join(o))
if __name__ == '__main__':
    write(os.path.join(sys.argv[1], 'cabo.pcapng'), False); write(os.path.join(sys.argv[1], 'wifi.pcapng'), True)
