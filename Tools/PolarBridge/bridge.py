"""Windows BLE transport for InFlow. No participant identity, disk recording or network.
ASCII pipe protocol: S,status,session; H,rx_us,session,bpm;
P,rx_us,session,frame,frame_ns,count,index,sample_ns,utc_us,gap,hz,ppg0,ppg1,ppg2,ambient,host_mono_ns.
"""
import asyncio
import os
import re
import sys
import threading
import time
from uuid import uuid4

from bleak import BleakClient, BleakScanner
from polar_packets import FrameClock, packet_time_hint, decode_ppg

CONTROL = "fb005c81-02e7-f387-1cad-8acd2d8df0c8"
DATA = "fb005c82-02e7-f387-1cad-8acd2d8df0c8"
HEART = "00002a37-0000-1000-8000-00805f9b34fb"
last_activity = time.monotonic()


def emit(line):
    global last_activity
    if not line.startswith("H,"):
        last_activity = time.monotonic()
    try:
        sys.stdout.write(line + "\n")
        sys.stdout.flush()
    except (BrokenPipeError, OSError):
        # Host was killed or left Play Mode without an orderly shutdown.
        os._exit(0)


def configuration(payload):
    sizes = {0: 2, 1: 2, 2: 2, 3: 4, 4: 1, 5: 4}
    options = {}
    i = 0
    while i < len(payload):
        code, count = payload[i:i + 2]
        width = sizes[code]
        i += 2
        if count == 0 or i + width * count > len(payload):
            raise ValueError("bad settings")
        options[code] = [int.from_bytes(payload[j:j+width], "little")
                         for j in range(i, i+width*count, width)]
        i += width * count
    # Query normal-mode settings. Never enable SDK mode or stop offline training.
    if 55 not in options[0] or 22 not in options[1] or 4 not in options.get(4, [4]):
        raise ValueError("unsupported configuration")
    return bytes([2, 1, 0, 1, 55, 0, 1, 1, 22, 0]) + (bytes([4, 1, 4]) if 4 in options else b"")


async def capture(device, stopping):
    session = uuid4().hex[:16]
    clock = FrameClock(55)
    replies = asyncio.Queue()
    frame = 0
    last_ppg = 0
    active = False
    started = False

    def status(value):
        emit(f"S,{value},{session}")

    def on_heart(_, raw):
        if len(raw) < 2:
            return
        size = 1 + (raw[0] & 1)
        if len(raw) < 1 + size:
            return
        bpm = int.from_bytes(raw[1:1+size], "little")
        emit(f"H,{time.time_ns() // 1000},{session},{bpm}")

    def on_ppg(_, raw):
        nonlocal frame, last_ppg, active
        if not raw or raw[0] != 1:
            return
        rx = time.time_ns() // 1000
        mono = time.perf_counter_ns()
        try:
            values = decode_ppg(raw)
            last = int.from_bytes(raw[1:9], "little")
            times, gap = clock.observe(last, len(values))
        except (ValueError, IndexError, OverflowError):
            status("bad_frame")
            return
        frame += 1
        rows = []
        for i, (stamp, (p0, p1, p2, amb)) in enumerate(zip(times, values)):
            utc = packet_time_hint(rx, last, stamp)
            rows.append(f"P,{rx},{session},{frame},{last},{len(values)},{i},{stamp},"
                        f"{utc},{gap if i == 0 else 0},55,{p0},{p1},{p2},{amb},{mono}")
        if not active:
            status("streaming")
            active = True
        emit("\n".join(rows))
        last_ppg = time.monotonic()

    status("connecting")
    async with BleakClient(device, timeout=12, winrt={"use_cached_services": False}) as client:
        async def command(message):
            await asyncio.wait_for(client.write_gatt_char(CONTROL, message, response=True), 4)
            answer = await asyncio.wait_for(replies.get(), 4)
            if len(answer) < 4 or answer[:3] != b"\xf0" + message[:2] or answer[3] != 0:
                raise ValueError("PMD command rejected")
            return answer[5:]

        try:
            await client.start_notify(CONTROL, lambda _, raw: replies.put_nowait(bytes(raw)))
            settings = await command(bytes([1, 1]))
            config = configuration(settings)
            await client.start_notify(DATA, on_ppg)
            # HR is a separate receipt-timed signal, never a substitute for raw PPG.
            try:
                await asyncio.wait_for(client.start_notify(HEART, on_heart), 4)
            except Exception:
                status("hr_unavailable")
            await command(config)
            started = True
            last_ppg = time.monotonic()
            while client.is_connected and not stopping.is_set():
                await asyncio.sleep(.25)
                if time.monotonic() - last_ppg > 5:
                    status("stalled")
                    break
        finally:
            if started and client.is_connected:
                try:
                    await asyncio.wait_for(command(bytes([3, 1])), 1.25)
                except Exception:
                    pass
            if not stopping.is_set():
                status("disconnected")


async def main(device_id):
    loop = asyncio.get_running_loop()
    stopping = asyncio.Event()
    parent_done = threading.Event()

    def watch_parent():
        try:
            sys.stdin.buffer.readline()
        finally:
            parent_done.set()
            loop.call_soon_threadsafe(stopping.set)

    def watchdog():
        # A frozen WinRT call can outlive asyncio cancellation. Unity will
        # relaunch a stalled child. Do not leave a BLE owner after host exit.
        while not parent_done.wait(2):
            if time.monotonic() - last_activity > 45:
                os._exit(3)
        time.sleep(2)
        os._exit(0)

    threading.Thread(target=watch_parent, daemon=True).start()
    threading.Thread(target=watchdog, daemon=True).start()
    names = {"polar sense " + device_id.lower(), "polar verity sense " + device_id.lower()}

    def matches(dev, adv):
        return (adv.local_name or dev.name or "").strip().lower() in names

    async def run():
        while not stopping.is_set():
            try:
                emit("S,scanning,")
                target = await BleakScanner.find_device_by_filter(matches, timeout=8.0)
                if target is not None:
                    await capture(target, stopping)
            except Exception as error:
                emit(f"S,retry_{type(error).__name__},")
            await asyncio.sleep(1.5)

    worker = asyncio.create_task(run())
    await stopping.wait()
    try:
        await asyncio.wait_for(asyncio.shield(worker), .45)
    except asyncio.TimeoutError:
        worker.cancel()
        await asyncio.gather(worker, return_exceptions=True)


if __name__ == "__main__":
    if len(sys.argv) != 2 or not re.fullmatch("[0-9a-fA-F]{8}", sys.argv[1]):
        raise SystemExit(2)
    asyncio.run(main(sys.argv[1]))
