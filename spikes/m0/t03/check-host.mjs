try { const response = await fetch('https://127.0.0.1:5443/health'); if (!response.ok) process.exitCode = 1; } catch (error) { console.error(error.cause?.code ?? error.name); process.exitCode = 1; }
