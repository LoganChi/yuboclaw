@echo off
setlocal

echo Starting NewsNow MCP Server (stdio -^> SSE bridge)...
echo.
echo Bridge:  supergateway on port 8000
echo Backend: newsnow-mcp-server (NewsNow API)
echo.
echo Press Ctrl+C to stop.
echo.

set BASE_URL=https://newsnow.busiyi.world
set NODE_OPTIONS=

npx -y supergateway --stdio "npx -y newsnow-mcp-server" --port 8000 --ssePath "/sse" --messagePath "/message"

endlocal
