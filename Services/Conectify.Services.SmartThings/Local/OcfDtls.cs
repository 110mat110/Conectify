using System.Net;
using System.Net.Sockets;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using X509Certificate = Org.BouncyCastle.X509.X509Certificate;

namespace Conectify.Services.SmartThings.Local;

/// <summary>
/// The client certificate the air conditioners authorise, read from PEM files. It is minted once
/// with the upstream smartthings-local <c>setup_cert.py</c> (see the README); the key may be RSA or EC.
/// </summary>
public sealed class ClientCredentials
{
    private readonly byte[][] chain;

    private ClientCredentials(byte[][] chain, AsymmetricKeyParameter key, string subject)
    {
        this.chain = chain;
        PrivateKey = key;
        Subject = subject;
    }

    public AsymmetricKeyParameter PrivateKey { get; }

    public string Subject { get; }

    public static ClientCredentials Load(string certificatePath, string keyPath)
    {
        if (!File.Exists(certificatePath))
        {
            throw new FileNotFoundException($"Client certificate not found at {certificatePath}.", certificatePath);
        }
        if (!File.Exists(keyPath))
        {
            throw new FileNotFoundException($"Client key not found at {keyPath}.", keyPath);
        }

        var certificates = new List<X509Certificate>();
        using (var text = File.OpenText(certificatePath))
        {
            var pem = new PemReader(text);
            object? item;
            while ((item = pem.ReadObject()) != null)
            {
                if (item is X509Certificate certificate)
                {
                    certificates.Add(certificate);
                }
            }
        }
        if (certificates.Count == 0)
        {
            throw new InvalidDataException($"No certificate in {certificatePath}.");
        }

        object? keyItem;
        using (var text = File.OpenText(keyPath))
        {
            keyItem = new PemReader(text).ReadObject();
        }
        var key = keyItem switch
        {
            AsymmetricCipherKeyPair pair => pair.Private,
            AsymmetricKeyParameter parameter when parameter.IsPrivate => parameter,
            _ => throw new InvalidDataException($"No private key in {keyPath}."),
        };

        return new ClientCredentials(certificates.Select(c => c.GetEncoded()).ToArray(), key, certificates[0].SubjectDN.ToString());
    }

    internal Certificate CertificateFor(TlsCrypto crypto) => new(chain.Select(crypto.CreateCertificate).ToArray());
}

/// <summary>
/// The DTLS 1.2 client the units accept: TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256 over P-256, the
/// max_fragment_length extension at 2^10 (without it the handshake stalls on the larger flights) and
/// the client certificate. The unit's own certificate is not checked against Samsung's OCF root:
/// neither upstream project does, and the unit is addressed by its fixed LAN address.
/// </summary>
internal sealed class OcfDtlsClient(BcTlsCrypto crypto, ClientCredentials credentials) : DefaultTlsClient(crypto)
{
    // A field, not the primary-constructor parameter: the nested Authentication reads it.
    private readonly ClientCredentials clientCredentials = credentials;

    /// <summary>The negotiated maximum fragment length in bytes, once the handshake is done.</summary>
    public int? FragmentLimit { get; private set; }

    public string Negotiated { get; private set; } = string.Empty;

    protected override ProtocolVersion[] GetSupportedVersions() => ProtocolVersion.DTLSv12.Only();

    protected override int[] GetSupportedCipherSuites() => [CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256];

    protected override IList<int> GetSupportedGroups(IList<int> namedGroupRoles) => [NamedGroup.secp256r1];

    public override IDictionary<int, byte[]> GetClientExtensions()
    {
        var extensions = TlsExtensionsUtilities.EnsureExtensionsInitialised(base.GetClientExtensions());
        TlsExtensionsUtilities.AddMaxFragmentLengthExtension(extensions, MaxFragmentLength.pow2_10);
        return extensions;
    }

    public override int GetHandshakeTimeoutMillis() => 30_000;

    public override TlsAuthentication GetAuthentication() => new Authentication(this);

    public override void NotifyHandshakeComplete()
    {
        base.NotifyHandshakeComplete();
        var parameters = m_context.SecurityParameters;
        FragmentLimit = parameters.MaxFragmentLength is >= 1 and <= 4 ? 1 << (8 + parameters.MaxFragmentLength) : null;
        Negotiated = $"{parameters.NegotiatedVersion}, suite 0x{parameters.CipherSuite:X4}, fragment limit {FragmentLimit?.ToString() ?? "none"}";
    }

    private sealed class Authentication(OcfDtlsClient owner) : TlsAuthentication
    {
        public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
        {
        }

        public TlsCredentials GetClientCredentials(CertificateRequest certificateRequest) =>
            new BcDefaultTlsCredentialedSigner(
                new TlsCryptoParameters(owner.m_context),
                (BcTlsCrypto)owner.Crypto,
                owner.clientCredentials.PrivateKey,
                owner.clientCredentials.CertificateFor(owner.Crypto),
                // The units offer sha256/ecdsa and sha256/rsa; the key decides which one signs.
                new SignatureAndHashAlgorithm(
                    Org.BouncyCastle.Tls.HashAlgorithm.sha256,
                    owner.clientCredentials.PrivateKey is RsaKeyParameters ? SignatureAlgorithm.rsa : SignatureAlgorithm.ecdsa));
    }
}

/// <summary>
/// UDP for BouncyCastle DTLS. Accepts datagrams from the unit on any source port and follows a
/// shifted one. During the handshake a cancellation aborts the (otherwise 30 s) wait.
/// </summary>
internal sealed class UdpDatagramTransport : DatagramTransport, IDisposable
{
    private readonly Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly IPAddress host;
    private readonly byte[] scratch = new byte[65536];
    private IPEndPoint remote;

    public UdpDatagramTransport(IPAddress host, int port)
    {
        this.host = host;
        remote = new IPEndPoint(host, port);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
    }

    public CancellationToken Cancellation { get; set; }

    public int RemotePort => remote.Port;

    // The extension caps each datagram the unit sends at 1024 bytes; ours stay within it too.
    public int GetSendLimit() => 1024;

    public int GetReceiveLimit() => 4096;

    public int Receive(byte[] buf, int off, int len, int waitMillis) => Receive(buf.AsSpan(off, len), waitMillis);

    public int Receive(Span<byte> buffer, int waitMillis)
    {
        var deadline = Environment.TickCount64 + Math.Max(1, waitMillis);
        while (true)
        {
            Cancellation.ThrowIfCancellationRequested();
            var left = deadline - Environment.TickCount64;
            if (left <= 0)
            {
                return -1;
            }

            // Short slices so a cancellation is noticed within half a second.
            socket.ReceiveTimeout = (int)Math.Clamp(left, 1, 500);
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int length;
            try
            {
                length = socket.ReceiveFrom(scratch, ref from);
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.TimedOut)
            {
                continue;
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset)
            {
                continue; // Windows: ICMP port unreachable from an earlier send
            }

            var endpoint = (IPEndPoint)from;
            if (!endpoint.Address.Equals(host))
            {
                continue;
            }
            if (endpoint.Port != remote.Port)
            {
                remote = new IPEndPoint(host, endpoint.Port);
            }

            length = Math.Min(length, buffer.Length);
            scratch.AsSpan(0, length).CopyTo(buffer);
            return length;
        }
    }

    public void Send(byte[] buf, int off, int len) => socket.SendTo(buf, off, len, SocketFlags.None, remote);

    public void Send(ReadOnlySpan<byte> buffer) => socket.SendTo(buffer, SocketFlags.None, remote);

    public void Close() => socket.Close();

    public void Dispose() => socket.Dispose();
}

/// <summary>One live DTLS session to one unit.</summary>
public sealed class DtlsConnection : IDisposable
{
    private readonly UdpDatagramTransport udp;
    private readonly DtlsTransport dtls;
    private bool disposed;

    private DtlsConnection(UdpDatagramTransport udp, DtlsTransport dtls, int? fragmentLimit, string negotiated)
    {
        this.udp = udp;
        this.dtls = dtls;
        FragmentLimit = fragmentLimit;
        Negotiated = negotiated;
    }

    public int? FragmentLimit { get; }

    public string Negotiated { get; }

    /// <summary>The port the unit answers from - the one dialled, or the one it moved the session to.</summary>
    public int Port => udp.RemotePort;

    public static DtlsConnection Open(IPAddress host, int port, ClientCredentials credentials, CancellationToken cancellation)
    {
        var udp = new UdpDatagramTransport(host, port) { Cancellation = cancellation };
        try
        {
            var client = new OcfDtlsClient(new BcTlsCrypto(new SecureRandom()), credentials);
            var dtls = new DtlsClientProtocol().Connect(client, udp);
            // From here on a stop request lets the owner finish cleanly (deregister, close_notify).
            udp.Cancellation = CancellationToken.None;
            return new DtlsConnection(udp, dtls, client.FragmentLimit, client.Negotiated);
        }
        catch
        {
            udp.Dispose();
            throw;
        }
    }

    public void Send(byte[] datagram) => dtls.Send(datagram, 0, datagram.Length);

    /// <summary>One decrypted datagram into <paramref name="buffer"/>; -1 when nothing came in time.</summary>
    public int Receive(byte[] buffer, int waitMillis) => dtls.Receive(buffer, 0, buffer.Length, waitMillis);

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        try
        {
            dtls.Close(); // close_notify, best effort
        }
        catch
        {
        }
        udp.Dispose();
    }
}

/// <summary>
/// Finds a unit's secure port. The port is not fixed (5684 is the OCF default; Samsung units land in
/// 49152-49160), plain CoAP discovery on 5683 is not answered by every unit, but the unit's one DTLS
/// socket answers a ClientHello sent to any of the candidates - from its own port. So one real
/// ClientHello goes to every candidate and the port the replies come from is the port to use. Sent
/// from one socket, so a NAT in front of the service lets each reply back in.
/// </summary>
public static class DtlsPortProbe
{
    public static readonly int[] CandidatePorts = [5684, .. Enumerable.Range(49152, 9)];

    public static IReadOnlyList<int> Probe(IPAddress host, IEnumerable<int> ports, ClientCredentials credentials, CancellationToken cancellation)
    {
        var hello = CaptureClientHello(credentials);
        var targets = ports.Distinct().ToArray();
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        var responders = new List<int>();
        var buffer = new byte[4096];
        for (var round = 0; round < 2 && responders.Count == 0; round++)
        {
            foreach (var port in targets)
            {
                socket.SendTo(hello, new IPEndPoint(host, port));
            }

            var deadline = Environment.TickCount64 + 1500;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var left = deadline - Environment.TickCount64;
                if (left <= 0)
                {
                    break;
                }

                socket.ReceiveTimeout = (int)Math.Clamp(left, 1, 500);
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    var length = socket.ReceiveFrom(buffer, ref from);
                    var endpoint = (IPEndPoint)from;
                    // A DTLS handshake record: content type 22, version major 0xFE.
                    if (endpoint.Address.Equals(host) && length > 13 && buffer[0] == 22 && buffer[1] == 0xFE && !responders.Contains(endpoint.Port))
                    {
                        responders.Add(endpoint.Port);
                    }
                }
                catch (SocketException e) when (e.SocketErrorCode is SocketError.TimedOut or SocketError.ConnectionReset)
                {
                }
            }
        }
        return responders;
    }

    private static byte[] CaptureClientHello(ClientCredentials credentials)
    {
        var capture = new CaptureTransport();
        try
        {
            new DtlsClientProtocol().Connect(new OcfDtlsClient(new BcTlsCrypto(new SecureRandom()), credentials), capture);
        }
        catch
        {
            // Aborted on purpose right after the first flight.
        }
        return capture.First ?? throw new InvalidOperationException("BouncyCastle produced no ClientHello.");
    }

    private sealed class CaptureTransport : DatagramTransport
    {
        public byte[]? First { get; private set; }

        public int GetReceiveLimit() => 4096;

        public int GetSendLimit() => 1024;

        public int Receive(byte[] buf, int off, int len, int waitMillis) => throw new OperationCanceledException();

        public int Receive(Span<byte> buffer, int waitMillis) => throw new OperationCanceledException();

        public void Send(byte[] buf, int off, int len)
        {
            First ??= buf.AsSpan(off, len).ToArray();
            throw new OperationCanceledException();
        }

        public void Send(ReadOnlySpan<byte> buffer)
        {
            First ??= buffer.ToArray();
            throw new OperationCanceledException();
        }

        public void Close()
        {
        }
    }
}
