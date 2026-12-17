using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DeskLink.Core;
using DeskLink.Core.Capture;
using DeskLink.Host.Capture;

namespace DeskLink.Host.Session;

internal static class ViewerSession
{
    public static async Task RunAsync(
        TcpListener listener,
        X509Certificate2 certificate,
        string pin,
        CancellationToken ct)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync(ct);
        client.NoDelay = true;
        Console.WriteLine("Viewer conectado!");
        await using NetworkStream networkStream = client.GetStream();
        await using SslStream stream = new(networkStream);
        
        try
        {
            await stream.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    
                    EnabledSslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12,
                    
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }
            );
            
            Console.WriteLine("TLS established.");
            Console.WriteLine();
        }
        catch(Exception ex) when (ex is AuthenticationException or IOException)
        {
            Console.WriteLine($"TLS authentication failed: {ex.Message}");
            return;
        }

        // send a random challenge plus our cert hash, the viewer has to prove it knows the pin
        byte[] challenge = RandomNumberGenerator.GetBytes(32);
        byte[] certHash = SHA256.HashData(certificate.RawData);
        
        byte[] payload = new byte[64];
        certHash.CopyTo(payload, 0);
        challenge.CopyTo(payload, 32);

        await MessageWriter.WriteAsync(stream, MessageType.AuthChallenge, payload);
        Console.WriteLine("Auth challenge sent.");
        
        byte[] expectedResponse = AuthenticationUtil.ComputePinProof(pin, challenge, certHash);
        bool authenticated = false;

        // only 5 tries, with a delay, so brute forcing the pin isn't free
        for(int attempt = 1; attempt <= 5; attempt++)
        {
            Message response = await MessageReader.ReadAsync(stream);
            if(response.Header.Type != MessageType.AuthResponse)
            {
                Console.WriteLine($"Unexpected message. Expected {MessageType.AuthResponse}.");
                return;
            }
            
            if(response.Payload.Length != expectedResponse.Length)
            {
                Console.WriteLine("Invalid authentication response.");
                continue;
            }
            
            // constant time compare so we don't leak the answer through timing
            if(CryptographicOperations.FixedTimeEquals(response.Payload, expectedResponse))
            {
                authenticated = true;
                break;
            }
            
            Console.WriteLine($"Invalid PIN attempt {attempt}/5.");
            
            await MessageWriter.WriteAsync(
                stream,
                MessageType.AuthFailure,
                Encoding.UTF8.GetBytes("Invalid PIN.")
            );
            
            await Task.Delay(500);
        }

        CryptographicOperations.ZeroMemory(expectedResponse);

        if(!authenticated)
        {
            Console.WriteLine("Authentication failed.");
            return;
        }

        Console.WriteLine("Successful authentication.");

        await MessageWriter.WriteAsync(stream, MessageType.AuthSuccess, Encoding.UTF8.GetBytes("Authentication successful."), ct);

        await SendFramesAsync(stream, ct);
    }

    private static async Task SendFramesAsync(SslStream stream, CancellationToken ct)
    {
        using DxgiScreenCapture capture = new();
        using JpegFrameEncoder encoder = new(80);

        byte[] encodedBuffer = new byte[ProtocolConstants.MaxPayloadSize]; // TODO: change later
        CapturedFrame? lastSent = null;

        while (!ct.IsCancellationRequested)
        {
            CapturedFrame? frame = capture.CaptureAsync(0, 1000);

            if(frame is null || ReferenceEquals(frame, lastSent))
            {
                await Task.Delay(15, ct);
                continue;
            }

            int length = encoder.Encode(frame, encodedBuffer);

            // TODO: uncomment this when it's done
            // await FrameMessageWriter.WriteAsync(stream, frame, encodedBuffer.AsMemory(0, length), ct);

            lastSent = frame;
        }
    }
}