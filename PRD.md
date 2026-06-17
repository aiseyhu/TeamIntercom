# Product Requirements Document (PRD)
**Project Name:** LocalNet Walkie-Talkie (P2P Intercom)
**Platform:** Windows Desktop
**Framework:** C# WPF (.NET 8)

## 1. Executive Summary
The goal is to build a serverless, Peer-to-Peer (P2P) desktop intercom application for Windows. The application allows users on the same local network (LAN/WLAN) to communicate using voice via a "Push-to-Talk" (PTT) mechanism. The application relies entirely on UDP Multicast for audio distribution, requiring no centralized server or external internet connection. 

## 2. Core Features (Scope)
* **Serverless P2P Audio:** Zero-configuration local network voice chat using UDP Multicast.
* **Global Push-to-Talk (PTT):** A system-wide keyboard hotkey that activates the microphone even when the app is minimized, unfocused, or a full-screen game is running.
* **In-App PTT:** A prominent "Speak" button in the graphical user interface.
* **Unobtrusive Operation:** The ability to minimize the application to the Windows System Tray, running silently in the background until the hotkey is pressed or incoming audio is detected.
* **Device Management:** Dropdown menus allowing the user to select their preferred input (microphone) and output (speaker) devices.

## 3. User Stories
* **US-1:** As a user, I want to press a designated keyboard shortcut to transmit my voice to all other active instances of the app on my local network.
* **US-2:** As a user, I want to click a button in the app to speak if I do not want to use the keyboard shortcut.
* **US-3:** As a user, I want the app to listen for incoming network audio continuously without requiring manual intervention.
* **US-4:** As a user, I want to select which microphone and speakers the app uses, in case I have multiple devices connected.
* **US-5:** As a user, I want to minimize the app to the system tray so it doesn't clutter my taskbar while I am using other applications.

## 4. Technical Architecture & Constraints
The AI must strictly adhere to this stack to avoid over-complicating the project with unnecessary external dependencies or central servers.

### 4.1 Tech Stack
* **Language:** C#
* **UI Framework:** Windows Presentation Foundation (WPF) / XAML
* **Runtime:** .NET 8.0 (or latest stable)
* **Audio Capture/Playback:** `NAudio` (NuGet package)
* **Audio Compression (Optional but recommended):** `Opus` or raw PCM if bandwidth is not a concern for the MVP.
* **Networking:** `System.Net.Sockets.UdpClient`

### 4.2 Network Specifications (UDP Multicast)
* **Protocol:** UDP
* **Multicast Address:** `224.1.1.1` (or allow user configuration).
* **Port:** `54321` (or allow user configuration).
* **Mechanism:** When PTT is active, the app captures audio via `NAudio`, converts it to a byte array, and sends it to the Multicast endpoint. Concurrently, a background thread continuously listening on the Multicast endpoint passes incoming bytes to an `NAudio` `BufferedWaveProvider` for playback.

### 4.3 Input Specifications (Global Hotkey)
* **Mechanism:** The application must use Windows API hooks to register a system-wide hotkey.
* **Implementation:** Use `user32.dll` -> `RegisterHotKey` and `UnregisterHotKey`.
* **Default Key:** Left Alt or a combination like `Ctrl + Shift + V` (must be configurable).

## 5. UI/UX Layout Specifications
The user interface should be contained within a single, small window. 

**Main Window Layout:**
* **Header:** App Title and connection status indicator (e.g., "Listening on Network").
* **Settings Section:**
    * Dropdown 1: Select Input Device (Microphone).
    * Dropdown 2: Select Output Device (Speaker).
    * Input Field: Configure PTT Hotkey.
* **Action Section:**
    * Large, distinct "Push to Talk" button. (Must change color/state while held down).
* **Footer:** Minimize to Tray button.

**System Tray Behavior:**
* Double-click the tray icon to restore the window.
* Right-click for a context menu: "Open", "Mute Incoming", "Exit".

## 6. Edge Cases & Error Handling Requirements
* **Multiple Network Adapters:** Windows machines often have Ethernet, Wi-Fi, and virtual adapters (like VPNs or VMs). The UDP Multicast implementation **must** bind to the correct local IP address facing the LAN, otherwise packets will route to the wrong interface. Provide a dropdown in the UI to select the Network Interface if auto-detection fails.
* **Windows Firewall:** The application must handle or log exceptions if the Windows Defender Firewall blocks UDP traffic on the specified port.
* **Device Disconnection:** If a USB headset is unplugged while the app is running, `NAudio` will throw an exception. The app must catch this, fall back to the default system device, and refresh the UI dropdowns.
* **Feedback Loop:** The app must *not* play back its own outgoing audio packets. It must filter out packets originating from its own IP address.

## 7. Phased Implementation Plan (For the AI Builder)
Instruct the AI to build this in the following sequence to ensure stability:

* **Phase 1: Basic UI & Audio Local Loopback.** Create the WPF window. Integrate NAudio. Create a button that, when held down, records audio and immediately plays it back to the local speakers. This validates device selection and audio engine setup.
* **Phase 2: Global Hotkey Hook.** Implement the `user32.dll` wrapper. Bind the global hotkey to trigger the Phase 1 audio loopback, proving it works when minimized.
* **Phase 3: The Network Layer.** Break the loopback. Pipe the microphone bytes into a `UdpClient` sending to `224.1.1.1`. Set up a separate `Task` running a listening `UdpClient` on the same address that pipes incoming bytes to the speakers.
* **Phase 4: Polish & Edge Cases.** Add the System Tray logic. Implement the logic to ignore self-sent packets. Handle audio device disconnection errors.