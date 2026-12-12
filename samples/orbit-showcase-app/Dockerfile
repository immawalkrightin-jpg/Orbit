FROM node:20-alpine AS web
WORKDIR /web
COPY package.json ./
RUN npm install
COPY public ./public
COPY src ./src
RUN npm run build

FROM python:3.11-slim AS runtime
WORKDIR /app
COPY requirements.txt ./
RUN pip install --no-cache-dir -r requirements.txt
COPY src/inference.py ./src/inference.py
COPY --from=web /web/dist ./static
EXPOSE 8200
CMD ["uvicorn", "src.inference:app", "--host", "0.0.0.0", "--port", "8200"]
