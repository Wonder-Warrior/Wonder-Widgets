# Wonder Widgets AI Proxy (Cloudflare Worker)

This keeps your Gemini API key hidden server-side so anyone using Wonder Widgets can use AI features without exposing your key in GitHub or the `.exe`.

## Quick Deploy (Free Tier: 100,000 requests/day)
1. Install Wrangler: `npm install -g wrangler`
2. Login: `wrangler login`
3. Deploy from this folder:
   ```bash
   wrangler deploy
   ```
4. Add your Gemini API key as an encrypted secret:
   ```bash
   wrangler secret put GEMINI_API_KEY
   ```
5. Copy the deployed `https://wonder-widgets-ai-proxy.<your-subdomain>.workers.dev` URL into `LyricsFocusAnalyzer.DefaultProxyUrl` (or paste it in the Lyrics AI settings).
