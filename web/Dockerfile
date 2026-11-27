FROM node:22-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci
# Copy only build sources so a host node_modules (e.g. Windows .bin shims) cannot overwrite the Linux install.
COPY index.html tsconfig.json vite.config.ts ./
COPY src ./src

# Vite inlines VITE_* variables at build time, so they must be supplied as build args.
ARG VITE_API_URL=http://localhost:8080/api/chat
ENV VITE_API_URL=$VITE_API_URL
RUN npm run build

FROM nginx:alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 80
