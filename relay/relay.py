"""Single-owner rendezvous and binary relay. Run behind an HTTPS reverse proxy."""
import asyncio
import hashlib
import hmac
import logging
import os
import re
import socket
import sys

from websockets.asyncio.server import serve
from websockets.exceptions import ConnectionClosed

HEX = re.compile(r"[a-f0-9]{64}")
LIMIT = 512 * 1024
TIMEOUT_CTX = getattr(asyncio, "timeout", None)


def digest(value):
    return hashlib.sha256(value.encode("ascii")).hexdigest()


def tune_socket(ws):
    transport = getattr(ws, "transport", None)
    if transport is None:
        return
    raw = transport.get_extra_info("socket")
    if raw is not None:
        try:
            raw.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        except OSError:
            pass


class Relay:
    def __init__(self, owner_hash):
        if not HEX.fullmatch(owner_hash):
            raise ValueError("missing owner credential hash")
        self.owner_hash = owner_hash
        self.owner = None
        self.peer = None

    def authorize(self, ws, req):
        # Reject before the WebSocket upgrade. No public registration, no rooms
        # selected by visitors, no access tokens in request paths or logs.
        denied = lambda: ws.respond(403, "Unavailable\n")
        try:
            if req.path != "/v1" or "Origin" in req.headers:
                return denied()
            header = req.headers["Authorization"]
            if not header.startswith("Bearer ") or not HEX.fullmatch(header[7:]):
                return denied()
            actual = digest(header[7:])
            ws.v2 = req.headers.get("X-SnapDeck-Wire") == "2"
            if hmac.compare_digest(actual, self.owner_hash):
                permit = req.headers["X-SnapDeck-Permit"]
                if not HEX.fullmatch(permit) or self.owner is not None:
                    return denied()
                ws.permit = permit
                ws.inviting = req.headers.get("X-SnapDeck-Invite") == "1"
                ws.parent = None
            else:
                host = self.owner
                if host is None or self.peer is not None or not hmac.compare_digest(actual, host.permit):
                    return denied()
                ws.parent = host
        except (KeyError, ValueError):
            return denied()
        return None

    async def connect(self, ws):
        tune_socket(ws)
        # Recheck the slot after the handshake to close simultaneous joins.
        if ws.parent is None:
            if self.owner is not None:
                return
            self.owner = ws
            try:
                await asyncio.wait_for(ws.wait_closed(), 150 if ws.inviting else None)
            except asyncio.TimeoutError:
                pass
            finally:
                if self.owner is ws:
                    self.owner = None
                if self.peer is not None and self.peer.parent is ws:
                    await self.peer.close()
            return
        host = ws.parent
        if host is not self.owner or self.peer is not None:
            return
        self.peer = ws
        tasks = []
        try:
            greeting = b"\x02" if (getattr(host, "v2", False) and getattr(ws, "v2", False)) else b"\x01"
            await asyncio.gather(host.send(greeting), ws.send(greeting))
            tasks = [asyncio.create_task(self.forward(host, ws)),
                     asyncio.create_task(self.forward(ws, host))]
            await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
        except ConnectionClosed:
            pass
        finally:
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)
            # Don't allow a second peer to inherit an authenticated stream.
            if self.owner is host:
                self.owner = None
            self.peer = None
            await asyncio.gather(host.close(), ws.close(), return_exceptions=True)

    @staticmethod
    async def forward(src, dst):
        async for frame in src:
            if not isinstance(frame, bytes) or not frame:
                return
            if TIMEOUT_CTX is not None:
                async with TIMEOUT_CTX(20):
                    await dst.send(frame)
            else:
                await asyncio.wait_for(dst.send(frame), 20)


async def main():
    relay = Relay(os.environ["SNAPDECK_OWNER_HASH"].strip())
    # Silence protocol dumps (including exceptions containing raw headers).
    logging.disable(logging.CRITICAL)
    async with serve(relay.connect, "127.0.0.1", int(sys.argv[1]), process_request=relay.authorize,
                     compression=None, open_timeout=6, close_timeout=2, max_size=LIMIT,
                     max_queue=32, write_limit=262144, ping_interval=10, ping_timeout=15,
                     server_header=None) as server:
        print("ready", server.sockets[0].getsockname()[1], flush=True)
        await asyncio.Future()


if __name__ == "__main__":
    asyncio.run(main())
