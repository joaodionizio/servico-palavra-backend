"""Proxy TCP de laboratório. Atrasa cada bloco nos dois sentidos."""
import asyncio
import os


async def relay(reader, writer, delay):
    try:
        while data := await reader.read(65536):
            await asyncio.sleep(delay)
            writer.write(data)
            await writer.drain()
    finally:
        writer.close()


async def handle(reader, writer):
    try:
        remote_reader, remote_writer = await asyncio.open_connection("sp37-db", 5432)
        delay = float(os.environ["SP37_DELAY_MS"]) / 1000
        await asyncio.gather(relay(reader, remote_writer, delay), relay(remote_reader, writer, delay))
    except (OSError, asyncio.CancelledError):
        writer.close()


async def main():
    server = await asyncio.start_server(handle, "0.0.0.0", 5432)
    async with server:
        await server.serve_forever()


asyncio.run(main())
