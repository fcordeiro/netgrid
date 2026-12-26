"""Gera chamadas, tráfego sem proteção e capturas de outros programas com quantidades conhecidas. Uso: python make_traffic.py pasta"""
import gzip, os, random, struct, sys, base64
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__))); import make_captures as m
PC, U, T = m.PC, m.udp, m.tcp; random.seed(7); d = sys.argv[1]; srv = lambda n: bytes([198, 51, 100, n])
whole = m.pk[:]                                     # captura completa de make_captures: vira os arquivos "de outro PC"
def rtp(seq, ts, ssrc, pt, n): return struct.pack('>BBHII', 0x80, pt, seq & 65535, ts & 0xffffffff, ssrc) + random.randbytes(n)
def save(name, ev): m.pk[:] = sorted(ev, key=lambda x: x[0]); m.write(os.path.join(d, name), False)
ev = []; t0 = 5000.0
# 20: voz com numeração que dá a volta, 60 perdas isoladas + 4 sequências de 5 = 80 de 3000; chegada alternando 0/12 ms; 1 em cada 100 chega depois do seguinte
lost = {i for i in range(25, 3000, 50)} | {b + k for b in (510, 1110, 1710, 2310) for k in range(5)}
for i in range(3000):
    t = t0 + i * .02
    if i not in lost: ev.append((t + (.03 if i % 100 == 60 else (i % 2) * .012), U(srv(20), PC, 50010, 50000, rtp(65400 + i, i * 960, 0x1111, 120, 120))))
    ev.append((t, U(PC, srv(20), 50000, 50010, rtp(100 + i, i * 960, 0x2222, 120, 120))))
for i in range(12):                                 # STUN: 35 ms de ida e volta
    tx = b'\x21\x12\xa4\x42' + bytes([i]) * 12; ev += [(t0 + i * 5, U(PC, srv(20), 50000, 50010, b'\0\1\0\0' + tx)), (t0 + i * 5 + .035, U(srv(20), PC, 50010, 50000, b'\1\1\0\0' + tx))]
# 21: cabeçalho próprio antes do RTP (vídeo em 32, voz em 27, que só começa 20 s depois), sem perda
for i in range(1800):
    for k in range(4): ev.append((t0 + i / 30 + k * .0005, U(srv(21), PC, 8801, 50001, b'\5' + random.randbytes(7) + b'\x10' + random.randbytes(23) + rtp(i * 4 + k, i * 3000, 0x3333, 98, 900))))
for i in range(2000): ev.append((t0 + 20 + i * .02, U(srv(21), PC, 8801, 50001, b'\5' + random.randbytes(7) + b'\x0f' + random.randbytes(18) + rtp(i, i * 960, 0x4444, 99, 90))))
# 22: canal TURN (4 bytes), e no meio o programa recomeça a numeração: não é perda
for i in range(1500): ev.append((t0 + i * .02, U(srv(22), PC, 3478, 50002, b'\x40\1' + struct.pack('>H', 100) + rtp(i if i < 700 else i + 20000, i * 960, 0x5555, 111, 88))))
# 23: jogo com tudo embaralhado; 24: QUIC. Nenhum pode virar "chamada"
for i in range(3000):
    ev += [(t0 + i * .02, U(srv(23), PC, 30000, 50003, random.randbytes(200))), (t0 + i * .02 + .001, U(PC, srv(23), 50003, 30000, random.randbytes(60))), (t0 + i * .02 + .002, U(srv(24), PC, 443, 50004, bytes([0x40 | random.randrange(64)]) + random.randbytes(1100)))]
save('chamada.pcapng', ev)

# ---- sem proteção ---- cada linha: destino, porta local, porta, textos enviados
A = lambda s: 'Authorization: ' + s + '\r\n'; b64 = lambda s: base64.b64encode(s.encode()).decode()
def get(host, extra='', path='/'): return f'GET {path} HTTP/1.1\r\nHost: {host}\r\n{extra}\r\n'
form = 'login=ana&senha=SEGREDO1'; ev = []; t = 6000.0; LAN = bytes([192, 168, 0, 1])
for dst, lp, port, msgs in [
    (srv(30), 60000, 80, [get('site.exemplo', 'Cookie: sid=SEGREDO2\r\n')] * 3), (LAN, 60001, 80, [get('192.168.0.1', A('Basic ' + b64('admin:SEGREDO3')))]),
    (srv(31), 60002, 8080, [f'POST /entrar HTTP/1.1\r\nHost: loja.exemplo\r\nContent-Type: application/x-www-form-urlencoded\r\nContent-Length: {len(form)}\r\n\r\n{form}']),
    (srv(32), 60003, 21, ['USER ana\r\n', 'PASS SEGREDO4\r\n', 'LIST\r\n']), (srv(33), 60004, 21, ['USER anonymous\r\n', 'PASS a@b\r\n']), (srv(34), 60005, 110, ['USER ana\r\n', 'PASS SEGREDO5\r\n']),
    (srv(35), 60006, 587, ['EHLO pc\r\n', 'STARTTLS\r\n']), (LAN, 60007, 23, ['admin\r\n']), (srv(36), 60008, 80, [get('au.download.windowsupdate.com', path='/x.cab')] * 5), (srv(37), 60009, 80, [get('ocsp.digicert.com')]),
    (srv(38), 60010, 80, [get('imagens.exemplo')]), (bytes([192, 168, 0, 40]), 60011, 554, ['OPTIONS rtsp://192.168.0.40/1 RTSP/1.0\r\nCSeq: 1\r\n\r\n'])]:
    seq = 1000
    for x in msgs: x = x.encode(); ev.append((t, T(PC, dst, lp, port, seq, 500, 0x18, 60000, x))); seq += len(x); t += .05; ev.append((t, T(dst, PC, port, lp, 500, seq, 0x10, 60000))); t += .05
save('aberto.pcapng', ev); m.pk[:] = whole

# ---- arquivos de outros programas ----
m.write(d + '/outro.pcapng', False); m.write(d + '/pktmon-wifi.pcapng', True)
def classic(path, link, big):
    e = '>' if big else '<'; o = [struct.pack(e + 'IHHiIII', 0xa1b2c3d4, 2, 4, 0, 0, 65535, link)]
    for ts, p in whole:
        ty = 0x800
        if isinstance(p, tuple):
            if link == 101: continue
            ty, p = p
        elif p[0] >> 4 == 6: ty = 0x86dd
        out = p[12:16] == PC or p[8:24] == m.P6 or ty == 0x806; f = p if link == 101 else (m.M2 + m.M1 if out else m.M1 + m.M2) + struct.pack('>H', ty) + p; u = int(ts * 1e6); o.append(struct.pack(e + 'IIII', u // 1000000, u % 1000000, len(f), len(f)) + f)
    open(path, 'wb').write(b''.join(o))
classic(d + '/ethernet.pcap', 1, True); classic(d + '/ip-puro.pcap', 101, False); gzip.open(d + '/compactada.pcap.gz', 'wb').write(open(d + '/ethernet.pcap', 'rb').read())
open(d + '/falsa.pcap', 'wb').write(b'isto nao e uma captura'); open(d + '/vazia.pcap', 'wb').write(struct.pack('<IHHiIII', 0xa1b2c3d4, 2, 4, 0, 0, 65535, 1)); open(d + '/cortada.pcap', 'wb').write(open(d + '/ethernet.pcap', 'rb').read()[:60000])
