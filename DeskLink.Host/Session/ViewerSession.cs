using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DeskLink.Core;
using DeskLink.Core.Capture;
using DeskLink.Host.Capture;
using SkiaSharp;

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
		catch (Exception ex) when (ex is AuthenticationException or IOException)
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
		for (int attempt = 1; attempt <= 5; attempt++)
		{
			Message response = await MessageReader.ReadAsync(stream);
			if (response.Header.Type != MessageType.AuthResponse)
			{
				Console.WriteLine($"Unexpected message. Expected {MessageType.AuthResponse}.");
				return;
			}

			if (response.Payload.Length != expectedResponse.Length)
			{
				Console.WriteLine("Invalid authentication response.");
				continue;
			}

			// constant time compare so we don't leak the answer through timing
			if (CryptographicOperations.FixedTimeEquals(response.Payload, expectedResponse))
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

		if (!authenticated)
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

		CapturedFrame? lastSent = null;
		
		Stopwatch sw = Stopwatch.StartNew();
		long lastStats = Environment.TickCount64;
		
		int sent = 0, skipped = 0;
		long captureMs = 0, encodeMs = 0, writeMs = 0;
		
		double maxFps = HostOptions.TargetFps;
		double targetFps = maxFps;
		const double MinFps = 10.0;

		while (!ct.IsCancellationRequested)
		{
			long frameStart = Stopwatch.GetTimestamp();
			long t0 = sw.ElapsedMilliseconds;
			CapturedFrame? frame = capture.CaptureAsync(0, 1000);
			long t1 = sw.ElapsedMilliseconds;
			
			if(frame is null || ReferenceEquals(frame, lastSent))
			{
				skipped++;
				await Task.Delay(15, ct);
				continue;
			}
			
			using SKData data = encoder.Encode(frame);
			long t2 = sw.ElapsedMilliseconds;
			
			await MessageWriter.WriteFrameAsync(stream, frame, data.AsSpan(), ct);
			long t3 = sw.ElapsedMilliseconds;
			
			captureMs += t1 - t0;
			encodeMs += t2 - t1;
			writeMs += t3 - t2;
			sent++;
			lastSent = frame;
			
			double budgetMs = 1000.0 / targetFps;
			double elapsedMs = (Stopwatch.GetTimestamp() - frameStart) * 1000.0 / Stopwatch.Frequency;
			double remainingMs = budgetMs - elapsedMs;
			
			if(remainingMs > 1)
				await Task.Delay(TimeSpan.FromMilliseconds(remainingMs), ct);
			
			long now = Environment.TickCount64;
			if(now - lastStats >= 1000)
			{
				double avgWorkMs = sent > 0 ? (double)(encodeMs + writeMs) / sent : 0;
				
				if(sent >= 5 && avgWorkMs > 0)
				{
					double budget = 1000.0 / targetFps;
					
					if(avgWorkMs > budget)
						targetFps = Math.Max(MinFps, targetFps - 2);
					else if(avgWorkMs < budget * 0.6)
						targetFps = Math.Min(maxFps, targetFps + 1);
				}
				
				Console.WriteLine($"sent {sent} skipped {skipped} | target {targetFps:0} fps | capture {captureMs} ms, encode {encodeMs} ms, write {writeMs} ms | {data.AsSpan().Length / 1024} KB");
				
				sent = skipped = 0;
				captureMs = encodeMs = writeMs = 0;
				lastStats = now;
			}
		}
	}
}