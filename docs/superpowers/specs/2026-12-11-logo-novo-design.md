# Logo novo — design curto

**Porquê:** o logo atual (quadrado cinzento-claro, raio preto numa seta circular) vem da fase preto e branco (0.9.6), não combina com o tema escuro + azul #2878FF e parece genérico. O utilizador quer um logo "mais top" antes do lançamento 1.0.

**Referência:** imagem do utilizador — quadrado azul-escuro arredondado, seta circular azul com brilho e marcas de conta-quilómetros, raio azul com um fio laranja ao meio.

**Abordagens**
- Usar a imagem tal como está: rejeitada (fundo branco, pormenores perdem-se a 16–32 px, sem fonte editável).
- **Redesenhar em vetor (escolhida):** SVG fiel ao estilo, fundo transparente, mais uma versão simplificada para tamanhos pequenos.

**Decidido**
- `build/logo/logo.svg` (completo) e `build/logo/logo-small.svg` (16–48 px: sem marcas nem brilho, traços mais grossos, quadrado com menos margem).
- Gerar a partir dos SVG: `app.ico` (16, 24, 32, 48 pequeno; 64, 128, 256 completo), `logo.png` 256, `splash.png` 380×150, `icon.png` do site.
- Sem roxo; azuis do tema; o laranja só como fio no raio.
- Entra na 1.0; o site só é publicado quando a 1.0 sair.

**Fica com o construtor:** ângulos, gradientes e tamanhos exatos.
