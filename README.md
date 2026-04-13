# Experimental DHCP Server on Linux (C# + libpcap)

## Overview

This repository contains a **rough experimental prototype** of a DHCP server written in C# that successfully runs on Linux.

The primary goal of this project was to validate the ability to handle DHCP traffic **at Layer 2 (Ethernet)** instead of relying on standard UDP sockets (`AF_INET`). This approach avoids typical issues related to:

* OS network stack behavior
* Firewall rules
* Socket binding limitations
* Broadcast handling inconsistencies

To achieve this, packet capture and injection are performed using **libpcap** via C# bindings.

---

## Key Idea

Instead of using `UdpClient` and relying on the kernel’s IP/UDP stack, this implementation:

* Works directly with raw Ethernet frames (L2)
* Uses `AF_PACKET`-style behavior through libpcap
* Manually constructs and parses DHCP packets

This provides full control over packet flow, at the cost of:

* Additional overhead
* External dependencies (libpcap)
* Reduced portability compared to pure socket-based solutions

---

## Libraries Used

This project reuses and adapts DHCP logic from the following open-source implementations:

* [https://github.com/Singulink/Singulink.Net.Dhcp](https://github.com/Singulink/Singulink.Net.Dhcp)
* [https://github.com/nanoframework/nanoFramework.IoT.Device/tree/main/devices/DhcpServer](https://github.com/nanoframework/nanoFramework.IoT.Device/tree/main/devices/DhcpServer)

### Modifications

The original libraries rely on `UdpClient` for network communication. In this repository:

* All UDP-based transport was **replaced**
* Packet handling is implemented using:

    * **PacketDotNet** (packet parsing/building)
    * **SharpPcap** (libpcap wrapper for capture/transmission)

Effectively:

* DHCP protocol logic is reused
* Network transport layer is fully rewritten

---

## Why libpcap?

Using libpcap allows:

* Direct access to Ethernet frames
* Reception of broadcast DHCP packets without OS filtering
* Independence from:

    * IP configuration
    * Firewall rules
    * Socket binding quirks

This is particularly useful for DHCP, which relies heavily on broadcast traffic during the discovery phase.

---

## Current State

This is **not production-ready code**.

Characteristics:

* Minimal validation
* Limited error handling
* No abstraction layers
* Hardcoded or simplified logic in places
* Intended purely as a **proof of concept**

Despite this, the core goal was achieved:

> DHCP server successfully responds to clients on Linux using raw packet capture/injection.

---

## Architecture (Simplified)

1. Capture raw Ethernet frames using SharpPcap
2. Parse packets via PacketDotNet
3. Extract DHCP messages
4. Process them using reused DHCP logic
5. Construct response packets manually
6. Inject packets back onto the network

---

## Disclaimer

This repository is a **technical experiment / draft**.

Do not use in production environments.

---
