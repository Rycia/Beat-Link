# Beat Link

A Windows x64 desktop app for a remote DJ and a visuals operator. Each 5 ms stereo packet carries the source name, current tempo and beat position. The receiver applies timing when it reads those samples for playback. This is a preview build. Rehearse before a show.

[Download the Windows ZIP](https://github.com/Rycia/Beat-Link/releases/latest) and extract the entire folder on both PCs. Run **Beat Link.exe**. No admin installation, browser or VPN is required. This build is unsigned.

## First session · VJ hosts, DJ connects

Beat Link runs one instance per Windows session. Either side can host. The host approves the connection and the joining PC retries after a drop. Audio always travels from DJ to VJ.

1. On the DJ PC, play a track with a checked beat grid. For [djay Pro on Windows](https://help.algoriddim.com/user-manual/djay-pro-windows/dj-tools/performance-tools/ableton-link), enable Ableton Link in Settings and turn SYNC on for the playing deck. No Ableton Live installation is needed. Select **DJ** in Beat Link, choose **djay Pro** under **BPM source** and pick one Windows recording device or playback loopback. Loopback includes all apps using that endpoint. Use a dedicated master output. ASIO-only or exclusive playback may need an interface loopback or a virtual cable.
2. On the VJ PC, enable [Link in Resolume](https://resolume.com/support/en/link) from View → Show Ableton Link and activate the Link button. Enable Link in Ableton Live if used. Start transport separately. Choose **VJ**, choose an output device, select **Host · accept incoming** and a connection method below. Click **Start host**, then **Copy invite**. Send the invite privately to the DJ. The secret after # must stay off stream.
3. On the DJ PC, select **Join · use invitation**, paste the complete invitation, choose the audio format and click **Connect**.
4. Compare the receiver ID over a separate trusted channel. The host can decline, accept once or trust this device for 24 hours. Capture starts after acceptance. Use **Revoke access** while stopped to clear approvals and invalidate previous invitations.
5. Test at low monitor volume before going live. **Send test tone** replaces 400 ms of the outgoing mix with a faded 660 Hz beep, including when the source is quiet. Viewers will hear it. Either operator can switch endpoints during a session. A switch can briefly interrupt audio.
6. For OBS, choose a virtual cable's playback endpoint on the VJ PC, then select its paired recording endpoint in OBS and Resolume External FFT. Monitor through OBS once, avoiding duplicate desktop capture. Alternatively capture the selected physical playback endpoint in OBS.

## BPM source and destination

### Mixxx → Resolume

1. On the DJ PC, create a dedicated virtual MIDI cable (for example, a loopMIDI port named Beat Link) before opening Mixxx. Leave the virtual port running.
2. In Mixxx, go to Options → Preferences → Controllers. Select that port, load the bundled **MIDI for light** mapping, enable the device and enable both beat and BPM output. Apply the settings.
3. In Beat Link select DJ, choose the master audio endpoint, then choose **Mixxx · MIDI for light** and the same MIDI input. Rescan audio if the port was added later.
4. On the VJ PC select Resolume via Link for phase and tempo. Play a track with a reliable beat grid. Watch the live BPM, beat progress, four-count and stereo spectrum. If needed click **Next beat = 1** on the DJ PC just before the next downbeat.

The [Mixxx mapping](https://github.com/mixxxdj/mixxx/blob/main/res/controllers/Midi_for_light-scripts.js) reports the selected deck on each beat via MIDI notes 50 and 52. It truncates BPM to a whole number and limits it to 50–177. Beat Link corrects phase on each pulse and starts a relative four-count with the first received beat. It cannot determine the actual bar downbeat from this mapping. Missing beats clear the tempo. Audio continues independently. The spectrum uses actual stereo samples at the sender or playback queue on the receiver.

### Link and OSC

Set these independently before connecting. The default route is **djay Pro → Resolume** with tempo and four-beat phase. On the receiving PC select **Resolume** under **BPM destination** and turn on Link in Resolume. Leave Link off in other apps if you only want Resolume to follow.

- App presets provide setup instructions for djay Pro, [Serato DJ Pro](https://support.serato.com/hc/en-us/articles/228009728-Using-Link), [VirtualDJ](https://virtualdj.com/wiki/abletonlink.html), Resolume and Ableton Live. Link shares a clock and reports a peer count. It cannot identify an app by name. Each named source preset needs exactly one Link peer. If multiple peers are detected the audio keeps flowing but outgoing timing pauses. Make sure the sole peer is the intended one.
- **Shared Link session** permits multiple peers. All Link destination presets drive the local session and affect every app that joins it.
- **Resolume OSC** sends BPM only to the OSC input port on this computer via /composition/tempocontroller/tempo. Enable OSC input in Resolume, match its port (usually 7000), and disable Link there. This keeps other Link sessions independent. OSC does not synchronize phase or confirm delivery.
- **Audio only** disables timing at the source. **Display only** shows received timing without sending it to any app.

## Connections

### Send an invite link

1. Both people should use version 2026.1226.1 or later. The recipient can choose **Enable links** once to register the current executable for `beatlink://` links on their Windows account. Repeat after moving the app. Registration is optional.
2. The host chooses the audio role, device and connection method, then **Start host → Copy invite link**. Send it privately. The link contains a temporary credential. Avoid posting it in public chats or on stream. Link handlers and clipboard history may retain it.
3. The recipient opens the link or clicks **Paste invite link** in Beat Link. This selects the complementary role. If a device is missing, choose it and click **Connect**. Review the host address, audio direction, device and BPM profile before accepting. No audio is sent on opening a link.
4. The host checks the device ID with the recipient and approves in-app. New links require a fresh decision even for a previously trusted device. Choosing **Accept for 24 hours** permits automatic retries for that device. An unused link expires in ten minutes. Once approved it is bound to one device for at most 24 hours while hosting. Stopping the host or generating another link invalidates the old link for new connections. Neither action replaces your network routing requirements.

The original **Copy invite** button provides a reusable address and secret for manual setup. Use **Revoke access** while stopped to rotate that secret and remove saved approvals.

### Connection protection and history

**Connection history** shows the latest 200 local events, including endpoint, time, outcome and abbreviated authenticated device ID when available. Clear history independently of active bans or select an IP and lift its ban. Windows account protection covers the saved history and active bans on normal close. The log excludes invite keys, audio and message contents.

The host permits 12 WebSocket connection attempts per known IP per rolling minute and 60 total per minute. Five invalid authentication proofs in five minutes block the address for 15 minutes. Timeouts and manual declines do not count. People sharing one public address share these limits. Short rate limits allow retry. A ban or invalid credential ends the current attempt.

Direct mode uses the socket address. Quick tunnels use CF-Connecting-IP from the loopback connector. Other proxies default to a shared limit without IP bans. Only enable **My local proxy overwrites X-Real-IP** if your trusted local reverse proxy always replaces the incoming header with the verified client IP. Without a reliable address Beat Link avoids banning the entire proxy.

- **Quick tunnel** starts the bundled official cloudflared helper with a temporary public URL and a loopback listener. It usually avoids inbound firewall rules and port forwarding. Outbound Cloudflare traffic must be allowed. [Cloudflare designates quick tunnels for testing](https://developers.cloudflare.com/tunnel/get-started/quick-tunnels/). Restarting creates a different URL and requires a new invite.
- **Direct** listens on all interfaces at TCP 47820 by default. Enter the host's reachable private IP, public IP or DNS name. Public hosting may need a firewall rule and router forwarding. A DNS record alone does not provide connectivity. Prefer a trusted LAN or secure proxy. No Windows firewall settings are changed.
- **Reverse proxy** listens on 127.0.0.1 only. Advertise an address such as `wss://dj.example.net/beat` and have your existing TLS proxy or managed tunnel pass WebSocket upgrades to `http://127.0.0.1:47820/beat` on the host. Use a stable domain for unattended reconnection.

Invites authenticate with a random shared secret and a per-installation signing key. Audio frames use AES-GCM. Direct ws connections expose transport metadata. The protocol has not been independently audited. Windows DPAPI protects preferences under %LOCALAPPDATA%\Rycia\Beat Link, including the last invitation, device keys, addresses and trust deadlines. Auto-retry runs for up to ten minutes after a drop while the joining app is running. A trusted device skips prompts until expiry. Declining or stopping the receiver ends retries. A new session never starts simply because you open the app.

### Using a game server hostname

On the hosting PC select Direct, enter a DNS-only address like `play.example.net:47820`, and set the port field to 47820. Forward external **TCP** 47820 to the hosting PC's reserved LAN address on TCP 47820. Permit that port for Beat Link on the appropriate firewall profile. The hostname must resolve to the router or relay forwarding the connection. An existing game port, UDP rule or game-specific SRV record will not automatically forward WebSockets. Leave the game rules in place. Test from another network.

### Using a stable Cloudflare Tunnel

In [Cloudflare Tunnels](https://developers.cloudflare.com/tunnel/get-started/), create a tunnel, install its Windows connector on the host using the instructions in your dashboard, and add a published application route for a dedicated subdomain. Set the service to HTTP and destination to `127.0.0.1:47820`. Keep the connector token private. In Beat Link select Reverse proxy and enter `wss://dj.example.net/beat` with your actual subdomain. The joining PC uses the invite including its private key.

## Timing and quality

Start with float PCM (48 kHz stereo, 3.072 Mbps before overhead) and a 60 ms playback buffer. Use 15 or 30 ms on stable connections, or 120–240 ms if the gap counter grows. Use Opus at 320 kbps for limited upload bandwidth. TCP retransmission, capture, output and rendering add latency. The bounded queue can skip old samples to catch up. A dropped connection cannot recover missing music.

The BPM display updates about 20 times per second during streaming. Beat Link reads the local Link session on the DJ PC. It does not infer tempo from raw audio. With no Link peer it reports audio only. The receiving PC drives its own local Link session, including other connected Link participants. Keep sender and receiver Link groups separate. On a shared LAN they may discover each other directly. Link discovery can require local multicast permissions. The beat lights show four-beat phase, not song position, cues or play state.

Check timing by recording a beat-synced flash with a kick in OBS. If the flash leads, increase the VJ Link offset in milliseconds. Timing is estimated from the capture buffer and output callback. Verify your actual devices and compensate for rendering latency.

## Build and checks

Use Windows x64, PowerShell 7, Git, CMake, Visual Studio 2022 with Desktop development with C++ and the Windows SDK, and a .NET 10 or 11 SDK with Windows desktop support. Review and run `./build.ps1` from the repository root. It fetches the pinned [Ableton Link source](https://github.com/Ableton/link/tree/fd3cc12552995f16dd91109b4122fd02d8594f9f) with Asio and verifies the [cloudflared release](https://github.com/cloudflare/cloudflared/releases/tag/2026.12.2) checksum. The build runs synthetic loopback tests and produces a portable ZIP in out. Tests do not capture or play physical audio, open a public tunnel, or change a running Link session.

Versioning follows YYYY.MMDD.revision using the local build day. Source is available at [Rycia/Beat-Link](https://github.com/Rycia/Beat-Link). Beat Link is distributed under GPL version 2 or later. See LICENSE and notices for dependency terms. The separate cloudflared executable is distributed under its own license. No affiliation with Ableton, VirtualDJ or Resolume.
